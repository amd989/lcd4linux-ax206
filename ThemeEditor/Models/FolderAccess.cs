using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ThemeEditor.Models
{
    /// <summary>Makes and opens security-scoped bookmarks. Only the Mac has them.</summary>
    public interface IBookmarks
    {
        /// <summary>A bookmark for a folder the app can read now, or null.</summary>
        string? Create(string folder);

        /// <summary>Starts access to a bookmark's folder and returns its path, or null when it is gone.</summary>
        string? Open(string bookmark, out bool stale);
    }

    /// <summary>
    /// Folder access for the Mac App Store build. Its sandbox lets the app read only what the user
    /// picked, so a theme opened on its own can't reach the fonts/ and images it points to, nor
    /// write the temp file a safe save needs. The user grants the theme's folder once; a
    /// security-scoped bookmark brings that access back on later runs. Other builds have no
    /// sandbox, and nothing here changes how they work.
    /// </summary>
    public sealed class FolderAccess
    {
        private readonly EditorSettings _settings;
        private readonly IBookmarks? _bookmarks;

        public FolderAccess(EditorSettings settings, IBookmarks? bookmarks)
        {
            _settings = settings;
            _bookmarks = bookmarks;
        }

        /// <summary>For this process: bookmarks on a sandboxed Mac, nothing elsewhere.</summary>
        public static FolderAccess ForThisApp(EditorSettings settings) =>
            new(settings, IsSandboxed && OperatingSystem.IsMacOS() ? new MacBookmarks() : null);

        /// <summary>True in the Mac App Store build, which macOS runs in the App Sandbox.</summary>
        public static bool IsSandboxed =>
            OperatingSystem.IsMacOS() && Environment.GetEnvironmentVariable("APP_SANDBOX_CONTAINER_ID") != null;

        /// <summary>Whether access has to be asked for: only with bookmarks (the sandbox), and only when the folder can't be listed.</summary>
        public bool NeedsGrant(string folder) => _bookmarks != null && !CanList(folder);

        /// <summary>Whether the folder's contents can be listed, which the sandbox refuses until it is granted.</summary>
        public static bool CanList(string folder)
        {
            try
            {
                using var entries = Directory.EnumerateFileSystemEntries(folder).GetEnumerator();
                entries.MoveNext();
                return true;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                return false;
            }
        }

        /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or inside it.</summary>
        public static bool Contains(string folder, string path)
        {
            var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (full.Equals(root, comparison)) return true;
            return full.StartsWith(root + Path.DirectorySeparatorChar, comparison);
        }

        /// <summary>
        /// The folder lcd4linux would run the theme from: the one holding themes/ when the theme
        /// sits in themes/&lt;Name&gt;/, else what <see cref="Theme.FindWorkspaceRoot"/> finds.
        /// </summary>
        public static string SuggestedWorkspaceRoot(string path)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            for (var d = dir; !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
            {
                if (string.Equals(Path.GetFileName(d), "themes", StringComparison.OrdinalIgnoreCase))
                    return Path.GetDirectoryName(d) ?? d;
            }
            return Theme.FindWorkspaceRoot(path);
        }

        /// <summary>
        /// Remembers access to a folder the user just picked (the picker grants it for this run).
        /// Folders inside it are dropped, as this one covers them. False when no bookmark could be made.
        /// </summary>
        public bool Remember(string folder)
        {
            if (_bookmarks == null) return false;
            var bookmark = _bookmarks.Create(folder);
            if (bookmark == null) return false;

            _settings.GrantedFolders.RemoveAll(g => Contains(folder, g.Path));
            _settings.GrantedFolders.Add(new GrantedFolder { Path = Path.GetFullPath(folder), Bookmark = bookmark });
            return true;
        }

        /// <summary>
        /// Opens every remembered folder, at startup. Ones that are gone are forgotten; stale
        /// bookmarks (the folder moved or was renamed) are made again. Returns whether the
        /// settings changed and should be saved.
        /// </summary>
        public bool RestoreAll()
        {
            if (_bookmarks == null) return false;

            bool changed = false;
            var kept = new List<GrantedFolder>();
            foreach (var granted in _settings.GrantedFolders)
            {
                var path = _bookmarks.Open(granted.Bookmark, out bool stale);
                if (path == null) { changed = true; continue; }

                if (stale || path != granted.Path)
                {
                    granted.Bookmark = _bookmarks.Create(path) ?? granted.Bookmark;
                    granted.Path = path;
                    changed = true;
                }
                kept.Add(granted);
            }
            _settings.GrantedFolders = kept;
            return changed;
        }

        /// <summary>The remembered folder that holds <paramref name="path"/>, if any.</summary>
        public string? GrantedFolderFor(string path) =>
            _settings.GrantedFolders.Select(g => g.Path).FirstOrDefault(folder => Contains(folder, path));
    }

    /// <summary>
    /// Security-scoped bookmarks through Foundation, called with objc_msgSend. Avalonia makes
    /// bookmarks too, but only opens their scope around its own streams; the editor reads fonts,
    /// images and configs with System.IO, so the scope has to stay open for the whole run.
    /// </summary>
    [SupportedOSPlatform("macos")]
    internal sealed class MacBookmarks : IBookmarks
    {
        private const string ObjC = "/usr/lib/libobjc.A.dylib";

        // NSURLBookmarkCreationWithSecurityScope and NSURLBookmarkResolutionWithSecurityScope.
        private const nuint CreationWithSecurityScope = 1 << 11;
        private const nuint ResolutionWithSecurityScope = 1 << 10;

        public string? Create(string folder)
        {
            var pool = objc_autoreleasePoolPush();
            try
            {
                var url = FileUrl(folder);
                var data = SendBookmarkData(url, Sel("bookmarkDataWithOptions:includingResourceValuesForKeys:relativeToURL:error:"),
                    CreationWithSecurityScope, IntPtr.Zero, IntPtr.Zero, out _);
                if (data == IntPtr.Zero) return null;

                var length = (int)SendNUInt(data, Sel("length"));
                var bytes = new byte[length];
                Marshal.Copy(Send(data, Sel("bytes")), bytes, 0, length);
                return Convert.ToBase64String(bytes);
            }
            finally
            {
                objc_autoreleasePoolPop(pool);
            }
        }

        public string? Open(string bookmark, out bool stale)
        {
            stale = false;
            byte[] bytes;
            try { bytes = Convert.FromBase64String(bookmark); }
            catch (FormatException) { return null; }

            var pool = objc_autoreleasePoolPush();
            try
            {
                var data = SendDataWithBytes(Class("NSData"), Sel("dataWithBytes:length:"), bytes, (nuint)bytes.Length);
                var url = SendResolve(Class("NSURL"), Sel("URLByResolvingBookmarkData:options:relativeToURL:bookmarkDataIsStale:error:"),
                    data, ResolutionWithSecurityScope, IntPtr.Zero, out byte isStale, out _);
                if (url == IntPtr.Zero) return null;
                if (SendBool(url, Sel("startAccessingSecurityScopedResource")) == 0) return null;

                // Access lasts as long as the URL and is never stopped: keep it for the whole run.
                Send(url, Sel("retain"));
                stale = isStale != 0;
                return Marshal.PtrToStringUTF8(Send(Send(url, Sel("path")), Sel("UTF8String")));
            }
            finally
            {
                objc_autoreleasePoolPop(pool);
            }
        }

        private static IntPtr FileUrl(string path)
        {
            var nsPath = SendString(Class("NSString"), Sel("stringWithUTF8String:"), path);
            return SendUrl(Class("NSURL"), Sel("fileURLWithPath:isDirectory:"), nsPath, 1);
        }

        private static IntPtr Class(string name) => objc_getClass(name);
        private static IntPtr Sel(string name) => sel_registerName(name);

        [DllImport(ObjC)] private static extern IntPtr objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport(ObjC)] private static extern IntPtr sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport(ObjC)] private static extern IntPtr objc_autoreleasePoolPush();
        [DllImport(ObjC)] private static extern void objc_autoreleasePoolPop(IntPtr pool);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern IntPtr Send(IntPtr receiver, IntPtr selector);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern nuint SendNUInt(IntPtr receiver, IntPtr selector);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern byte SendBool(IntPtr receiver, IntPtr selector);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern IntPtr SendString(IntPtr receiver, IntPtr selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern IntPtr SendUrl(IntPtr receiver, IntPtr selector, IntPtr path, byte isDirectory);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern IntPtr SendBookmarkData(IntPtr receiver, IntPtr selector, nuint options, IntPtr keys, IntPtr relativeTo, out IntPtr error);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern IntPtr SendDataWithBytes(IntPtr receiver, IntPtr selector, byte[] bytes, nuint length);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern IntPtr SendResolve(IntPtr receiver, IntPtr selector, IntPtr data, nuint options, IntPtr relativeTo, out byte stale, out IntPtr error);
    }
}
