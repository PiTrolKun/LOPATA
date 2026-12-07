using System.IO;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass]
public sealed class FirstLaunchPlanTests
{
    [TestMethod]
    public void BasePythonIncludesCpuAndTheDetectedGpuProfile()
    {
        var gpu = new GpuPassport { Name = "NVIDIA GeForce", VramGb = 16 };
        CollectionAssert.AreEqual(new[] { HardwareRuntimeCatalog.PythonCpuId }, FirstLaunchPlan.PythonComponents([gpu], []));
        CollectionAssert.AreEquivalent(new[] { HardwareRuntimeCatalog.PythonCpuId, HardwareRuntimeCatalog.PythonCudaId },
            FirstLaunchPlan.PythonComponents([gpu], [8]));
        CollectionAssert.AreEquivalent(new[] { HardwareRuntimeCatalog.PythonCpuId, HardwareRuntimeCatalog.PythonCuda128Id },
            FirstLaunchPlan.PythonComponents([gpu], [12]));
    }

    [TestMethod]
    public void UtilitySelectionReusesExistingSystemPrerequisites()
    {
        var portable = FirstLaunchPlan.UtilityComponents(new HashSet<string>());
        var withPrerequisites = FirstLaunchPlan.UtilityComponents(new HashSet<string> { "viewer.webview2", "runtime.tesseract" });
        Assert.Contains("runtime.ffmpeg", portable);
        Assert.DoesNotContain("viewer.pdfjs", portable);
        Assert.Contains("viewer.pdfjs", withPrerequisites);
        Assert.Contains("language.tesseract.rus", withPrerequisites);
        Assert.DoesNotContain("runtime.whisper.cpu", withPrerequisites);
    }

    [TestMethod]
    public void LowerSpecComputerGetsCpuOptionsInEverySelectedDirection()
    {
        var weak = new ComputerPassport { RamTotalGb = 8, Gpus = [new() { Name = "Integrated", VramGb = 1 }] };
        var options = FirstLaunchPlan.Recommend(FirstLaunchPlan.Directions, weak).ToArray();
        CollectionAssert.AreEquivalent(FirstLaunchPlan.Directions.Where(kind => kind != ResultKind.ThreeD).ToArray(),
            options.Select(item => item.Direction).Distinct().ToArray());
        Assert.IsFalse(options.Any(item => item.NeedsCore || item.Id == "ImageVision"));
        Assert.Contains("ImageTools", options.Select(item => item.Id).ToArray());
    }

    [TestMethod]
    public void ThreeDHasItsOwnDefaultFolderAndNoDownloadYet()
    {
        Assert.Contains(ResultKind.ThreeD, FirstLaunchPlan.Directions);
        Assert.AreEqual(Path.Combine(FirstLaunchPlan.DefaultResultPath(ResultKind.Documents), "3D"),
            FirstLaunchPlan.DefaultResultPath(ResultKind.ThreeD));
        Assert.IsFalse(FirstLaunchPlan.Recommend([ResultKind.ThreeD], new ComputerPassport { RamTotalGb = 64 }).Any());
    }

    [TestMethod]
    public void CoreCanUseSecondGpuAndSharedPartsAreIdentifiedOnce()
    {
        var ready = new ComputerPassport
        {
            RamTotalGb = 12,
            Gpus = [new() { Name = "Integrated", VramGb = 1 }, new() { Name = "Dedicated", VramGb = 10 }]
        };
        var options = FirstLaunchPlan.Recommend([ResultKind.Music, ResultKind.Video, ResultKind.Documents, ResultKind.Code], ready).ToArray();
        Assert.AreEqual("CodingAssistant", options.First(item => item.Direction == ResultKind.Code).Id);
        Assert.AreEqual(2, options.SelectMany(FirstLaunchPlan.PartIds).Count(id => id == FirstLaunchPlan.Core));
        Assert.AreEqual(1, options.SelectMany(FirstLaunchPlan.PartIds).Distinct().Count(id => id == FirstLaunchPlan.Core));
        var videoAndMusic = options.Where(item => item.Id is "VideoTools" or "MusicTools").SelectMany(FirstLaunchPlan.PartIds);
        Assert.AreEqual(2, videoAndMusic.Count(id => id == "runtime.ffmpeg"));
        Assert.IsFalse(FirstLaunchPlan.Recommend([ResultKind.Video], ready).Any(option => option.NeedsCore));
    }

    [TestMethod]
    public void StorageRoutesByTypeAndCanStillReadLegacyPaths()
    {
        var path = Path.GetTempPath();
        var settings = new StorageSettings { Results = new() { Locations = [new() { Path = path, LimitGb = 0.0000001 }] } };
        foreach (var kind in FirstLaunchPlan.Directions) Assert.AreEqual(path, settings.ResultFolder(kind));
        foreach (var kind in FirstLaunchPlan.Directions) settings.ResultFolders[kind] = Path.Combine(path, kind.ToString());
        foreach (var kind in FirstLaunchPlan.Directions) Assert.AreEqual(Path.Combine(path, kind.ToString()), settings.ResultFolder(kind));
        Assert.AreEqual(path, settings.Results.Locations[0].Path);
    }

    [TestMethod]
    public void ResumeUsesOnlyRemainingBytesAndReportsActualDiskConstraint()
    {
        var path = Path.GetTempPath();
        var part = new FirstLaunchPart("model", "Model", "local", 100, 100, path, path, false, 35);
        Assert.AreEqual(65L, FirstLaunchPlan.Remaining(part));
        Assert.AreEqual(0L, FirstLaunchPlan.Remaining(part with { Available = true }));
        Assert.ThrowsExactly<WorkspaceCapacityException>(() =>
            FirstLaunchPlan.RequireSpace([part with { DownloadBytes = long.MaxValue / 2 }]));
    }
}
