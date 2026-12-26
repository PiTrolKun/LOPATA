using System.Diagnostics;
using System.IO;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class SongClipReferenceMemoryTests
{
    private const long GiB = 1L << 30;
    private const long Model = LetItOutModel.TotalBytes, Kv = 482344960, Projector = 2L * 1193058784 + (512L << 20);
    private const long MinFree = Model + Kv + Projector + 6 * GiB;
    private static readonly LiteraryModelMemoryMetadata Metadata = new("gemma4", 30, 262144, 0, Model)
        { EmbeddingLength = 2048, HeadCount = 8, KvHeadCount = 2, KeyLength = 256, ValueLength = 256 };
    private static readonly LetItOutMemoryPolicy Policy = new(Model, Kv, Enumerable.Repeat(428212736L, 30).ToArray())
        { ExtraHostBytes = Projector, ExtraGpuBytes = 2 * GiB };
    private static readonly RuntimeDevice Device = new("test", "adapter", 8 * GiB, 8 * GiB);

    [TestMethod, DataRow(8192), DataRow(7680), DataRow(7168), DataRow(0)]
    public void SingleCopyUsesCpuOnlyAtThePhysicalBoundary(int freeMiB)
    {
        var gpu = freeMiB == 0 ? null : Device with { FreeBytes = (long)freeMiB << 20 };
        var free = MinFree;
        var placement = new SongClipReferenceMemory(() => new(32 * GiB, free));
        var (plan, context) = placement.Place(Metadata, Policy, gpu, 0, "test");
        Assert.IsTrue(placement.DirectCpu);
        Assert.AreEqual(new LetItOutMemoryPlan("Cpu", 0, 0, Model + Kv + Projector), plan);
        Assert.AreEqual(8192, context);
        placement.Recheck(Policy, plan, context, gpu, "test");
        using var server = new LlamaServerRuntimeService(new(new UserProfileStore(), new IpLocationService()));
        server.ConfigureLetItOut(null, null, referenceMemory: placement);
        var info = new ProcessStartInfo();
        server.AddLetItOutArguments(info);
        Assert.IsTrue(info.ArgumentList.Contains("--no-repack"));
        Assert.AreEqual("none", info.ArgumentList[info.ArgumentList.IndexOf("--load-mode") + 1]);
        free--;
        var error = Assert.Throws<LetItOutMemoryException>(() => placement.Recheck(Policy, plan, context, gpu, "test"));
        Assert.AreEqual(MinFree, error.RequiredBytes);
        Assert.AreEqual(free, error.AvailableBytes);
        Assert.Throws<LetItOutMemoryException>(() => placement.Place(Metadata, Policy, gpu, 0, "test"));
        free = 4 * GiB;
        placement.CheckReserve();
        free--;
        Assert.AreEqual("SongClip.DirRef.MemoryChanged", Assert.Throws<LetItOutMemoryException>(placement.CheckReserve).Message);
    }

    [TestMethod]
    public void NormalPlacementBusyHardwareAndUnknownInventoryStayDistinct()
    {
        var ram = new LiteraryRamReservePolicy.Physical(64 * GiB, 55 * GiB);
        var placement = new SongClipReferenceMemory(() => ram);
        var expected = LetItOutContextPolicy.Place(Metadata, Policy, Device, b => ram.For(b).Allowed);
        Assert.AreEqual(expected, placement.Place(Metadata, Policy, Device, 0, "test"));
        Assert.IsFalse(placement.DirectCpu);
        ram = new(64 * GiB, MinFree);
        Assert.Throws<LetItOutMemoryException>(() => placement.Place(Metadata, Policy, Device, 0, "test"));
        Assert.IsFalse(placement.DirectCpu);
        ram = new(32 * GiB, MinFree);
        Assert.Throws<LetItOutMemoryException>(() => placement.Place(Metadata, Policy, Device with { TotalBytes = 24 * GiB }, 0, "test"));
        Assert.IsFalse(placement.DirectCpu);
        ram = default;
        Assert.AreEqual("SongClip.DirRef.MemoryUnknown",
            Assert.Throws<LetItOutMemoryException>(() => placement.Place(Metadata, Policy, Device, 0, "test")).Message);
    }

    [TestMethod, DataRow("ru"), DataRow("en")]
    public void WarningExplainsTheBudgetAndTheManualAlternative(string language)
    {
        var locale = new LocalizationService();
        locale.Load(language);
        foreach (var key in new[] { "LetItOut.RamRequired", "LetItOut.VramChanged", "SongClip.DirRef.MemoryChanged",
                     "SongClip.DirRef.MemoryUnknown", "LetItOut.Preparation.EngineRequired" })
        {
            var error = new LetItOutMemoryException(key);
            var warning = SongClipControl.ReferenceWarning(error, locale.T, locale.T);
            Assert.IsFalse(warning.Contains(key) || warning.Contains("SongClip."));
            StringAssert.Contains(warning, language == "ru" ? "ручным" : "manual");
        }
        var denied = new LetItOutMemoryException("LetItOut.RamRequired") { RequiredBytes = MinFree, AvailableBytes = 17 * GiB };
        var detailed = SongClipControl.ReferenceWarning(new BackgroundOperationFailedException(denied.Message, denied), locale.T, locale.T);
        StringAssert.Contains(detailed, "22");
        StringAssert.Contains(detailed, "17");
        Assert.IsFalse(detailed.Contains("LetItOut.") || detailed.Contains("SongClip."));
        var context = SongClipControl.ReferenceWarning(new LetItOutChatContextException(), locale.T, locale.T);
        StringAssert.Contains(context, locale.T("SongClip.DirRef.DescriptionTooLong"));
        Assert.IsFalse(context.Contains("LetItOut.") || context.Contains("SongClip."));
    }

    [TestMethod]
    public async Task BeatLocatorIsAuditedAndOverridesInheritedCacheOnlyInTheWorker()
    {
        using var files = new MusicProjectTests.Files();
        using var audit = ComponentAudit.UseTestStore(Path.Combine(files.Root, "audit"), enabled: true);
        var info = new ProcessStartInfo();
        info.Environment["NUMBA_CACHE_LOCATOR_CLASSES"] = "InTreeCacheLocator";
        info.Environment["NUMBA_CACHE_DIR"] = "shared";
        var original = Environment.GetEnvironmentVariable("NUMBA_CACHE_DIR");
        var job = Path.Combine(files.Root, "путь 🎞", new string('a', 100), new string('b', 64));
        await SongClipBeatCache.ConfigureAsync(info, job, CancellationToken.None);
        Assert.AreEqual(job, info.Environment["LOPATA_SONG_CLIP_JOB"]);
        Assert.AreEqual(Path.Combine(job, "numba-cache"), info.Environment["NUMBA_CACHE_DIR"]);
        Assert.AreEqual("song_clip_numba.SongClipCacheLocator", info.Environment["NUMBA_CACHE_LOCATOR_CLASSES"]);
        Assert.AreEqual(original, Environment.GetEnvironmentVariable("NUMBA_CACHE_DIR"));
    }
}
