using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ThemeEditor.Models;
using Xunit;

namespace ThemeEditor.Tests
{
    /// <summary>The bundled samples and the sandboxed Mac build's folder access.</summary>
    public sealed class StorePackagingTests : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("theme-editor-store").FullName;

        public void Dispose() => Directory.Delete(_dir, recursive: true);

        [Fact]
        public void TheBuildBundlesTheRepositorysThemesAndFonts()
        {
            // The test project references the app, so its output gets the app's Samples/ too.
            var root = SampleLibrary.FindRoot(AppContext.BaseDirectory);

            Assert.NotNull(root);
            var samples = SampleLibrary.List(root!);
            var repoThemes = Directory.EnumerateDirectories(Path.Combine(ConfigDocumentTests.RepoRoot, "themes"))
                .Count(d => Directory.EnumerateFiles(d, "*.conf").Any());
            Assert.Equal(repoThemes, samples.Count);
            Assert.Contains(samples, s => s.Name == "SimpleBlue" && s.PreviewPath != null);
            Assert.True(File.Exists(Path.Combine(root!, "fonts", "roboto", "LICENSE.txt")));
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(root!, "fonts"), "*_preview.png", SearchOption.AllDirectories));
        }

        [Fact]
        public void TheMacBundleKeepsSamplesInResources()
        {
            // Contents/MacOS holds the executable, Contents/Resources the samples.
            var macOS = Path.Combine(_dir, "Editor.app", "Contents", "MacOS");
            var samples = Path.Combine(_dir, "Editor.app", "Contents", "Resources", "Samples");
            Directory.CreateDirectory(macOS);
            Directory.CreateDirectory(Path.Combine(samples, "themes"));

            Assert.Equal(samples, SampleLibrary.FindRoot(macOS));
            Assert.Null(SampleLibrary.FindRoot(_dir));
        }

        [Fact]
        public void TheMacStoreSamplesAreOnlyThemesMadeForThisProject()
        {
            // publish.sh ships only these to the Mac App Store; the rest of themes/ are other
            // people's GPL-3.0 designs (pkg/store/README.md, Notes).
            var listed = File.ReadAllLines(Path.Combine(ConfigDocumentTests.RepoRoot, "pkg", "store", "macos", "samples.txt"))
                .Select(line => line.Split('#')[0].Trim())
                .Where(line => line.Length > 0)
                .ToList();

            Assert.NotEmpty(listed);
            foreach (var theme in listed)
            {
                var dir = Path.Combine(ConfigDocumentTests.RepoRoot, "themes", theme);
                Assert.True(Directory.Exists(dir), $"samples.txt lists {theme}, which is not in themes/");
                // Themes with graphics from elsewhere credit them in Credits.md.
                Assert.False(File.Exists(Path.Combine(dir, "Credits.md")), $"{theme} uses graphics from elsewhere");
                foreach (var conf in Directory.GetFiles(dir, "*.conf"))
                {
                    var text = File.ReadAllText(conf);
                    Assert.DoesNotContain("turing-smart-screen-python", text);
                    // Its images are in its own folder, not borrowed from another theme.
                    foreach (Match image in Regex.Matches(text, @"'themes/([^/']+)/"))
                        Assert.Equal(theme, image.Groups[1].Value);
                }
            }
        }

        [Theory]
        // Avalonia's native layer reads NSUserDefaults.
        [InlineData("NSPrivacyAccessedAPICategoryUserDefaults", "CA92.1")]
        // stat, fstat, lstat, fstatat: the runtime and the editor reading modification times.
        [InlineData("NSPrivacyAccessedAPICategoryFileTimestamp", "C617.1")]
        // mach_absolute_time, in SkiaSharp and the runtime's timers.
        [InlineData("NSPrivacyAccessedAPICategorySystemBootTime", "35F9.1")]
        // statfs, fstatfs, in the runtime.
        [InlineData("NSPrivacyAccessedAPICategoryDiskSpace", "E174.1")]
        public void TheMacPrivacyManifestDeclaresTheApisTheBuildUses(string category, string reason)
        {
            // App Store Connect flags an upload that calls one of these without a reason (ITMS-91053).
            var manifest = XDocument.Load(Path.Combine(ConfigDocumentTests.RepoRoot, "pkg", "store", "macos", "PrivacyInfo.xcprivacy"));
            var declared = manifest.Descendants("key")
                .Where(k => k.Value == "NSPrivacyAccessedAPIType")
                .Select(k => k.Parent!)
                .ToDictionary(
                    entry => ((XElement)entry.Elements("key").First(k => k.Value == "NSPrivacyAccessedAPIType").NextNode!).Value,
                    entry => ((XElement)entry.Elements("key").First(k => k.Value == "NSPrivacyAccessedAPITypeReasons").NextNode!)
                        .Elements("string").Select(s => s.Value).ToList());

            Assert.True(declared.ContainsKey(category), $"{category} is not declared");
            Assert.Contains(reason, declared[category]);
        }

        [Fact]
        public void ACopiedSampleOpensWithItsFontsAndImages()
        {
            var root = ConfigDocumentTests.RepoRoot;
            var sample = SampleLibrary.List(root).Single(s => s.Name == "SimpleWhite");
            var destination = Path.Combine(_dir, "My themes");

            var config = SampleLibrary.CopyTo(sample, root, destination, replace: false);

            Assert.Equal(Path.Combine(destination, "themes", "SimpleWhite", Path.GetFileName(sample.ConfigPath)), config);
            var theme = Theme.Load(config);
            Assert.Equal(destination, theme.WorkspaceRoot);
            // SimpleWhite points at its own background as themes/SimpleWhite/background.png.
            Assert.Equal(Path.Combine(destination, "themes", "SimpleWhite", "background.png"),
                Path.GetFullPath(theme.ResolvePath("themes/SimpleWhite/background.png")!));
            var fonts = theme.Widgets.Select(w => w.Find("font")?.Value).Where(v => v != null)
                .Select(v => ConfigDocument.Unquote(v!)).Distinct().ToList();
            Assert.NotEmpty(fonts);
            Assert.All(fonts, f => Assert.StartsWith(destination, theme.ResolvePath(f)));
        }

        [Fact]
        public void CopyingAgainKeepsEditsUnlessAskedToReplace()
        {
            var root = ConfigDocumentTests.RepoRoot;
            var sample = SampleLibrary.List(root).Single(s => s.Name == "SimpleBlue");
            var config = SampleLibrary.CopyTo(sample, root, _dir, replace: false);
            File.WriteAllText(config, "# edited");
            var extra = Path.Combine(Path.GetDirectoryName(config)!, "mine.png");
            File.WriteAllText(extra, "x");

            SampleLibrary.CopyTo(sample, root, _dir, replace: false);
            Assert.Equal("# edited", File.ReadAllText(config));

            SampleLibrary.CopyTo(sample, root, _dir, replace: true);
            Assert.Equal(File.ReadAllText(sample.ConfigPath), File.ReadAllText(config));
            Assert.False(File.Exists(extra));
        }

        [Fact]
        public void AFolderOnlyNeedsGrantingInTheSandbox()
        {
            var missing = Path.Combine(_dir, "not-there");

            Assert.False(new FolderAccess(new EditorSettings(), null).NeedsGrant(missing));
            Assert.True(new FolderAccess(new EditorSettings(), new FakeBookmarks()).NeedsGrant(missing));
            Assert.False(new FolderAccess(new EditorSettings(), new FakeBookmarks()).NeedsGrant(_dir));
        }

        [Fact]
        public void ContainsMatchesWholeFolderNamesOnly()
        {
            var folder = Path.Combine(_dir, "lcd");
            Assert.True(FolderAccess.Contains(folder, folder));
            Assert.True(FolderAccess.Contains(folder + Path.DirectorySeparatorChar, Path.Combine(folder, "themes", "a.conf")));
            Assert.False(FolderAccess.Contains(folder, Path.Combine(_dir, "lcd4linux", "a.conf")));
            Assert.False(FolderAccess.Contains(folder, _dir));
        }

        [Fact]
        public void TheSuggestedFolderIsTheOneHoldingThemes()
        {
            var config = Path.Combine(_dir, "share", "themes", "Blue", "blue.conf");
            Assert.Equal(Path.Combine(_dir, "share"), FolderAccess.SuggestedWorkspaceRoot(config));

            var loose = Path.Combine(_dir, "loose.conf");
            Assert.Equal(_dir, FolderAccess.SuggestedWorkspaceRoot(loose));
        }

        [Fact]
        public void RememberingAFolderReplacesTheFoldersInsideIt()
        {
            var settings = new EditorSettings();
            var access = new FolderAccess(settings, new FakeBookmarks());
            var inner = Path.Combine(_dir, "themes", "Blue");

            Assert.True(access.Remember(inner));
            Assert.True(access.Remember(_dir));

            var granted = Assert.Single(settings.GrantedFolders);
            Assert.Equal(_dir, granted.Path);
            Assert.Equal(_dir, access.GrantedFolderFor(Path.Combine(inner, "blue.conf")));
            Assert.Null(access.GrantedFolderFor(Path.GetTempPath()));
        }

        [Fact]
        public void RestoringForgetsGoneFoldersAndRenewsStaleBookmarks()
        {
            var bookmarks = new FakeBookmarks();
            var settings = new EditorSettings();
            var access = new FolderAccess(settings, bookmarks);
            var kept = Path.Combine(_dir, "kept");
            var moved = Path.Combine(_dir, "moved");
            var gone = Path.Combine(_dir, "gone");
            access.Remember(kept);
            access.Remember(moved);
            access.Remember(gone);
            bookmarks.Gone.Add(gone);
            bookmarks.MovedTo[moved] = Path.Combine(_dir, "renamed");

            Assert.True(access.RestoreAll());

            Assert.Equal(new[] { kept, Path.Combine(_dir, "renamed") }, settings.GrantedFolders.Select(g => g.Path));
            Assert.Equal("bookmark:" + Path.Combine(_dir, "renamed"), settings.GrantedFolders[1].Bookmark);
            Assert.False(access.RestoreAll());
        }

        [Fact]
        public void SettingsRoundTripAndSurviveAMissingOrBrokenFile()
        {
            var path = Path.Combine(_dir, "sub", "settings.json");
            Assert.Null(EditorSettings.Load(path).SamplesFolder);

            var settings = new EditorSettings { SamplesFolder = _dir };
            settings.GrantedFolders.Add(new GrantedFolder { Path = _dir, Bookmark = "abc" });
            settings.Save(path);

            var loaded = EditorSettings.Load(path);
            Assert.Equal(_dir, loaded.SamplesFolder);
            Assert.Equal("abc", Assert.Single(loaded.GrantedFolders).Bookmark);

            File.WriteAllText(path, "{ not json");
            Assert.Empty(EditorSettings.Load(path).GrantedFolders);
        }

        /// <summary>Bookmarks as "bookmark:path"; folders can be made to disappear or move.</summary>
        private sealed class FakeBookmarks : IBookmarks
        {
            public HashSet<string> Gone { get; } = new();
            public Dictionary<string, string> MovedTo { get; } = new();

            public string? Create(string folder) => "bookmark:" + folder;

            public string? Open(string bookmark, out bool stale)
            {
                var path = bookmark["bookmark:".Length..];
                stale = MovedTo.TryGetValue(path, out var moved);
                if (Gone.Contains(path)) return null;
                return stale ? moved : path;
            }
        }
    }
}

namespace ThemeEditor.Tests
{
    public class SamplesDialogTests
    {
        [Avalonia.Headless.XUnit.AvaloniaFact]
        public void TheGalleryListsEverySampleAndReturnsThePick()
        {
            var samples = SampleLibrary.List(ConfigDocumentTests.RepoRoot);
            var owner = new Avalonia.Controls.Window();
            owner.Show();

            var pick = ThemeEditor.Views.SamplesDialog.PickAsync(owner, samples);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            var dialog = Assert.Single(owner.OwnedWindows);
            var list = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(dialog)
                .OfType<Avalonia.Controls.ListBox>().Single();
            Assert.Equal(samples.Count, list.ItemCount);

            list.SelectedIndex = 2;
            var create = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(dialog)
                .OfType<Avalonia.Controls.Button>().Single(b => Equals(b.Content, "Create…"));
            Assert.True(create.IsEnabled);
            create.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.True(pick.IsCompleted);
            Assert.Equal(samples[2], pick.Result);
        }
    }
}
