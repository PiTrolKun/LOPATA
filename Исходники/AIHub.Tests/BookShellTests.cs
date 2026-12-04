using AIHub.Services.Books;
using AIHub.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace AIHub.Tests;

[TestClass]
public sealed class BookShellTests
{
    [TestMethod]
    public void MergesOwnedOverlapAndRestoresSeparateSettings()
    {
        var root = @"Software\AIHub.Tests\" + Guid.NewGuid().ToString("N");
        var original = root + @"\BookShellIntegration";
        var merged = original + "Merged";
        var executable = typeof(BookShellTests).Assembly.Location;
        var book = new BookShellIntegration(executable, root);
        var image = new ImageShellIntegration(executable, root);
        var commands = new BookImageShellCommands(image, true, "LOPATA", "WebP", "Double size");
        static string Localize(string key) => key == "BookConverter.ToFormat" ? "To {0}" : "Books";
        try
        {
            using (var other = Registry.CurrentUser.CreateSubKey(root + @"\Foreign")) other.SetValue("Keep", "yes");
            book.Apply(true, Localize);
            for (var pass = 0; pass < 2; pass++) book.Apply(true, Localize, commands, _ => true);
            using (var removed = Registry.CurrentUser.OpenSubKey(original)) Assert.IsNull(removed);
            using (var branch = Registry.CurrentUser.OpenSubKey(merged)!)
            {
                Assert.AreEqual("Document", branch.GetValue("MultiSelectModel"));
                using var bookVerb = branch.OpenSubKey(@"shell\epub")!;
                Assert.AreEqual("Single", bookVerb.GetValue("MultiSelectModel"));
                using var imageVerb = branch.OpenSubKey(@"shell\01-webp\command")!;
                StringAssert.Contains((string)imageVerb.GetValue("")!, "--shell-image webp");
            }
            using (var generic = Registry.CurrentUser.OpenSubKey(image.RegisteredPath)!)
                StringAssert.Contains((string)generic.GetValue("AppliesTo")!, ".txt");
            book.Apply(true, Localize, commands with { Enabled = false }, _ => true);
            using (var restored = Registry.CurrentUser.OpenSubKey(original)) Assert.IsNotNull(restored);
            using (var removed = Registry.CurrentUser.OpenSubKey(merged)) Assert.IsNull(removed);
            using (var other = Registry.CurrentUser.OpenSubKey(root + @"\Foreign")!) Assert.AreEqual("yes", other.GetValue("Keep"));
            book.Apply(false, Localize, commands, _ => true);
            using (var generic = Registry.CurrentUser.OpenSubKey(image.RegisteredPath)!) Assert.IsNull(generic.GetValue("AppliesTo"));
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(root, false); }
    }

    [TestMethod]
    public void SingleFileParserRejectsBatchAndCommandInjection()
    {
        Assert.ThrowsExactly<InvalidDataException>(() => BookShellRequest.Parse(["--shell-book", "epub", "--", "C:\\one.txt", "C:\\two.txt"]));
        Assert.ThrowsExactly<InvalidDataException>(() => BookShellRequest.Parse(["--shell-book", "exe", "--", "C:\\one.txt"]));
        Assert.ThrowsExactly<InvalidDataException>(() => BookShellRequest.Parse(["--shell-book", "pdf", "--", "one.txt"]));
        Assert.ThrowsExactly<InvalidDataException>(() => BookShellRequest.Parse(["--shell-book", "txt", "--", "C:\\x\n.txt"]));
    }

    [TestMethod]
    public void RegistryVerbsAreSingleAndDoNotChangeOtherOwners()
    {
        var parent = @"Software\AIHub.Tests\" + Guid.NewGuid().ToString("N");
        var path = parent + @"\BookShellIntegration";
        try
        {
            var integration = new BookShellIntegration(typeof(BookShellTests).Assembly.Location, parent);
            integration.Apply(true, key => key == "BookConverter.ToFormat" ? "To {0}" : "Text to book");
            Assert.IsTrue(integration.IsEnabled);
            using (var root = Registry.CurrentUser.OpenSubKey(path)!)
            {
                Assert.AreEqual("Single", root.GetValue("MultiSelectModel"));
                using var verb = root.OpenSubKey(@"shell\epub")!; Assert.AreEqual("Single", verb.GetValue("MultiSelectModel"));
                using var command = verb.OpenSubKey("command")!;
                StringAssert.Contains((string)command.GetValue("")!, "--shell-book epub -- \"%1\"");
            }
            integration.Apply(false, _ => ""); Assert.IsFalse(integration.IsEnabled);
            using (var foreign = Registry.CurrentUser.CreateSubKey(path)) { foreign.SetValue("LOPATA.Owner", "other"); foreign.SetValue("keep", "foreign-data"); }
            Assert.ThrowsExactly<InvalidOperationException>(() => integration.Apply(true, _ => ""));
            integration.Apply(false, _ => "");
            using var remaining = Registry.CurrentUser.OpenSubKey(path)!; Assert.AreEqual("foreign-data", remaining.GetValue("keep"));
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(parent, false); }
    }
}
