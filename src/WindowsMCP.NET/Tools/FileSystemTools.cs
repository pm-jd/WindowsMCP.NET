using System.ComponentModel;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Server;
using ModelContextProtocol.Protocol;

namespace WindowsMcpNet.Tools;

[McpServerToolType]
public static class FileSystemTools
{
    private const int MaxReadBytes = 1_000_000; // 1 MB text limit

    [McpServerTool(Name = "FileSystem", Destructive = true, OpenWorld = true, ReadOnly = false)]
    [Description("File system operations. mode: read, write, read_base64, write_base64, copy, move, delete, list, search, info.")]
    public static CallToolResult FileSystem(
        [Description("Operation to perform")] FileSystemMode mode,
        [Description("Primary path (file or directory)")] string path,
        [Description("Destination path (for copy/move)")] string? destination = null,
        [Description("Text content to write (for mode=write), or Base64 data (for mode=write_base64)")] string? content = null,
        [Description("Search pattern (for mode=list/search, e.g. '*.txt')")] string? pattern = null,
        [Description("Recursive search (for mode=list/search)")] bool recursive = false,
        [Description("Encoding for read/write (utf8 default)")] string encoding = "utf8",
        [Description("Append instead of overwrite (for mode=write)")] bool append = false,
        [Description("Skip first N entries (line-based for read, item-based for list/search)")] int offset = 0,
        [Description("Max items to return (0 = unlimited for read; default 200 for list/search)")] int limit = 0,
        [Description("Overwrite destination if it exists (for copy/move)")] bool overwrite = true,
        [Description("Include hidden files and directories in list/search results")] bool show_hidden = false,
        [Description("Output format (json applies to list/search/info). json shapes: " +
                     "list/search={path, pattern, recursive, items:[{type:'file'|'dir', path, size?, modified?}], count, offset, limit, has_more, next_offset}; " +
                     "info file={type:'file', path, size, created, modified, accessed, attributes}; " +
                     "info dir={type:'directory', path, files, subdirs, created, modified, attributes}; " +
                     "info missing={type:'missing', path}")]
        OutputFormat format = OutputFormat.Markdown)
    {
        try
        {
            return mode switch
            {
                FileSystemMode.Read        => ToolHelpers.TextResult(ReadFile(path, encoding, offset, limit)),
                FileSystemMode.Write       => ToolHelpers.TextResult(WriteFile(path, content, encoding, append)),
                FileSystemMode.Copy        => ToolHelpers.TextResult(CopyFile(path, destination, overwrite)),
                FileSystemMode.Move        => ToolHelpers.TextResult(MoveFile(path, destination, overwrite)),
                FileSystemMode.Delete      => ToolHelpers.TextResult(DeleteFile(path)),
                FileSystemMode.List        => ListDirectory(path, pattern, recursive, show_hidden, offset, ToolHelpers.ResolveLimit(limit), format),
                FileSystemMode.Search      => SearchFiles(path, pattern, recursive, show_hidden, offset, ToolHelpers.ResolveLimit(limit), format),
                FileSystemMode.ReadBase64  => ToolHelpers.TextResult(ReadFileBase64(path)),
                FileSystemMode.WriteBase64 => ToolHelpers.TextResult(WriteFileBase64(path, content)),
                FileSystemMode.Info        => GetInfo(path, format),
                _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
            };
        }
        catch (Exception ex)
        {
            return ToolHelpers.ErrorResult(ex);
        }
    }

    private static bool IsJson(OutputFormat format) => format == OutputFormat.Json;

    private static string ReadFile(string path, string enc, int offset, int limit)
    {
        var fileInfo = new FileInfo(path);
        if (!fileInfo.Exists)
            throw new FileNotFoundException($"File not found: {path}");
        if (fileInfo.Length > MaxReadBytes)
            throw new InvalidOperationException($"File too large ({fileInfo.Length:N0} bytes). Max is {MaxReadBytes:N0} bytes.");

        if (offset == 0 && limit == 0)
            return File.ReadAllText(path, GetEncoding(enc));

        var lines = File.ReadAllLines(path, GetEncoding(enc));
        var slice = (offset > 0 ? lines.Skip(offset) : lines);
        if (limit > 0)
            slice = slice.Take(limit);
        return string.Join(Environment.NewLine, slice);
    }

    private static string WriteFile(string path, string? content, string enc, bool append)
    {
        if (content is null)
            throw new ArgumentException("'content' is required for mode=write.");

        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        if (append)
            File.AppendAllText(path, content, GetEncoding(enc));
        else
            File.WriteAllText(path, content, GetEncoding(enc));

        return $"{(append ? "Appended" : "Written")} {content.Length} character(s) to {path}";
    }

    private static string ReadFileBase64(string path)
    {
        var fileInfo = new FileInfo(path);
        if (!fileInfo.Exists)
            throw new FileNotFoundException($"File not found: {path}");
        if (fileInfo.Length > MaxReadBytes)
            throw new InvalidOperationException($"File too large ({fileInfo.Length:N0} bytes). Max is {MaxReadBytes:N0} bytes.");

        var bytes = File.ReadAllBytes(path);
        return Convert.ToBase64String(bytes);
    }

    private static string WriteFileBase64(string path, string? content)
    {
        if (content is null)
            throw new ArgumentException("'content' is required for mode=write_base64 (Base64-encoded data).");

        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var bytes = Convert.FromBase64String(content);
        File.WriteAllBytes(path, bytes);
        return $"Written {bytes.Length} byte(s) to {path}";
    }

    private static string CopyFile(string source, string? dest, bool overwrite)
    {
        if (dest is null)
            throw new ArgumentException("'destination' is required for mode=copy.");

        if (Directory.Exists(source))
            return CopyDirectory(source, dest, overwrite);

        var destDir = Path.GetDirectoryName(dest);
        if (!string.IsNullOrEmpty(destDir))
            Directory.CreateDirectory(destDir);

        File.Copy(source, dest, overwrite: overwrite);
        return $"Copied {source} → {dest}";
    }

    private static string CopyDirectory(string source, string dest, bool overwrite)
    {
        var srcDir = new DirectoryInfo(source);
        Directory.CreateDirectory(dest);
        int count = 0;

        foreach (var file in srcDir.EnumerateFiles("*", SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(source, file.FullName);
            var destFile = Path.Combine(dest, relativePath);
            var destFileDir = Path.GetDirectoryName(destFile);
            if (!string.IsNullOrEmpty(destFileDir))
                Directory.CreateDirectory(destFileDir);
            file.CopyTo(destFile, overwrite);
            count++;
        }

        return $"Copied directory {source} → {dest} ({count} file(s))";
    }

    private static string MoveFile(string source, string? dest, bool overwrite)
    {
        if (dest is null)
            throw new ArgumentException("'destination' is required for mode=move.");

        if (Directory.Exists(source))
        {
            Directory.Move(source, dest);
            return $"Moved directory {source} → {dest}";
        }

        var destDir = Path.GetDirectoryName(dest);
        if (!string.IsNullOrEmpty(destDir))
            Directory.CreateDirectory(destDir);

        File.Move(source, dest, overwrite: overwrite);
        return $"Moved {source} → {dest}";
    }

    private static void ValidateNotProtected(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd('\\');
        var protectedRoots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Path.GetPathRoot(Environment.SystemDirectory),
        };
        foreach (var root in protectedRoots)
        {
            if (!string.IsNullOrEmpty(root) && full.Equals(root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Refusing to delete protected system path: {path}");
        }
    }

    private static string DeleteFile(string path)
    {
        ValidateNotProtected(path);
        if (File.Exists(path))
        {
            File.Delete(path);
            return $"Deleted file: {path}";
        }
        if (Directory.Exists(path))
        {
            UnlinkDirectoryLinks(new DirectoryInfo(path));
            try
            {
                Directory.Delete(path, recursive: true);
            }
            catch (UnauthorizedAccessException)
            {
                // Directory.Delete does not remove read-only files or directories: clear the
                // attribute and try once more. Only after a failure, so a delete that fails for
                // another reason (a file in use) does not leave the attributes changed.
                ClearReadOnly(new DirectoryInfo(path));
                Directory.Delete(path, recursive: true);
            }
            return $"Deleted directory: {path}";
        }
        return $"Path not found: {path}";
    }

    /// <summary>Removes every directory link (junction, directory symbolic link) below <paramref name="dir"/> as a
    /// link, without entering it. A recursive <see cref="Directory.Delete(string, bool)"/> failed on a tree with a
    /// junction with "The parameter is incorrect : 'link'" on the GitHub windows-latest runner (not on the
    /// developer machine) — the runtime calls <c>DeleteVolumeMountPoint</c> on a junction before removing it, and
    /// that call reports the error on some Windows versions; a non-recursive delete is a plain
    /// <c>RemoveDirectory</c>, which removes only the link and never touches its target.</summary>
    private static void UnlinkDirectoryLinks(DirectoryInfo dir)
    {
        if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
            return; // the path itself is a link: Directory.Delete removes only the link

        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true };
        foreach (var sub in dir.EnumerateDirectories("*", options))
        {
            if (sub.Attributes.HasFlag(FileAttributes.ReparsePoint))
                sub.Delete(); // non-recursive: RemoveDirectory on the link itself
            else
                UnlinkDirectoryLinks(sub);
        }
    }

    /// <summary>Clears <see cref="FileAttributes.ReadOnly"/> on <paramref name="dir"/> and everything below it.
    /// A reparse point (junction, symbolic link) is neither changed nor entered, so the link's target is never
    /// touched — <see cref="Directory.Delete(string, bool)"/> removes only the link itself.</summary>
    private static void ClearReadOnly(DirectoryInfo dir)
    {
        if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
            return;
        if (dir.Attributes.HasFlag(FileAttributes.ReadOnly))
            dir.Attributes &= ~FileAttributes.ReadOnly;

        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true };
        foreach (var entry in dir.EnumerateFileSystemInfos("*", options))
        {
            if (entry is DirectoryInfo sub)
                ClearReadOnly(sub);
            else if (entry.Attributes.HasFlag(FileAttributes.ReadOnly) && !entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                entry.Attributes &= ~FileAttributes.ReadOnly;
        }
    }

    private static CallToolResult ListDirectory(string path, string? pattern, bool recursive,
        bool showHidden, int offset, int limit, OutputFormat format)
    {
        if (!Directory.Exists(path))
            throw new DirectoryNotFoundException($"Directory not found: {path}");

        var searchOption = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var pat = pattern ?? "*";

        var (page, hasMore) = ToolHelpers.Paginate(
            Directory.EnumerateFileSystemEntries(path, pat, searchOption)
                .Where(e => showHidden || !IsHidden(e))
                .OrderBy(e => e),
            offset, limit);

        if (IsJson(format))
        {
            var items = page.Select(e =>
            {
                if (Directory.Exists(e))
                    return (object)new { type = "dir", path = e };
                var fi = new FileInfo(e);
                return new { type = "file", path = e, size = fi.Length, modified = fi.LastWriteTime.ToString("o") };
            }).ToList();

            return ToolHelpers.JsonResult(new
            {
                path,
                pattern = pat,
                recursive,
                items,
                count = items.Count,
                offset,
                limit,
                has_more = hasMore,
                next_offset = hasMore ? offset + items.Count : (int?)null,
            });
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Contents of: {path}");
        sb.AppendLine($"Pattern: {pat}{(recursive ? " (recursive)" : "")}");
        sb.AppendLine();

        foreach (var entry in page)
        {
            if (Directory.Exists(entry))
                sb.AppendLine($"[DIR]  {entry}");
            else
            {
                var fi = new FileInfo(entry);
                sb.AppendLine($"[FILE] {entry}  ({fi.Length:N0} bytes, {fi.LastWriteTime:yyyy-MM-dd HH:mm})");
            }
        }

        sb.Append('\n').Append(ToolHelpers.FormatPaginationFooter(page.Count, offset, limit, hasMore, "item"));
        return ToolHelpers.TextResult(sb.ToString().TrimEnd());
    }

    private static CallToolResult SearchFiles(string path, string? pattern, bool recursive,
        bool showHidden, int offset, int limit, OutputFormat format)
    {
        if (!Directory.Exists(path))
            throw new DirectoryNotFoundException($"Directory not found: {path}");

        var searchOption = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var pat = pattern ?? "*";

        var (page, hasMore) = ToolHelpers.Paginate(
            Directory.EnumerateFiles(path, pat, searchOption)
                .Where(f => showHidden || !IsHidden(f))
                .OrderBy(f => f),
            offset, limit);

        if (IsJson(format))
        {
            var items = page.Select(f =>
            {
                var fi = new FileInfo(f);
                return new { path = f, size = fi.Length, modified = fi.LastWriteTime.ToString("o") };
            }).ToList();

            return ToolHelpers.JsonResult(new
            {
                path,
                pattern = pat,
                recursive,
                items,
                count = items.Count,
                offset,
                limit,
                has_more = hasMore,
                next_offset = hasMore ? offset + items.Count : (int?)null,
            });
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Search in: {path}");
        sb.AppendLine($"Pattern: {pat}{(recursive ? " (recursive)" : "")}");
        sb.AppendLine();

        foreach (var file in page)
        {
            var fi = new FileInfo(file);
            sb.AppendLine($"{file}  ({fi.Length:N0} bytes)");
        }

        sb.Append('\n').Append(ToolHelpers.FormatPaginationFooter(page.Count, offset, limit, hasMore, "file"));
        return ToolHelpers.TextResult(sb.ToString().TrimEnd());
    }

    private static CallToolResult GetInfo(string path, OutputFormat format)
    {
        if (File.Exists(path))
        {
            var fi = new FileInfo(path);
            if (IsJson(format))
            {
                return ToolHelpers.JsonResult(new
                {
                    type = "file",
                    path = fi.FullName,
                    size = fi.Length,
                    created = fi.CreationTime.ToString("o"),
                    modified = fi.LastWriteTime.ToString("o"),
                    accessed = fi.LastAccessTime.ToString("o"),
                    attributes = fi.Attributes.ToString(),
                });
            }
            return ToolHelpers.TextResult($"Type:         File\n" +
                   $"Path:         {fi.FullName}\n" +
                   $"Size:         {fi.Length:N0} bytes\n" +
                   $"Created:      {fi.CreationTime:yyyy-MM-dd HH:mm:ss}\n" +
                   $"Modified:     {fi.LastWriteTime:yyyy-MM-dd HH:mm:ss}\n" +
                   $"Accessed:     {fi.LastAccessTime:yyyy-MM-dd HH:mm:ss}\n" +
                   $"Attributes:   {fi.Attributes}");
        }
        if (Directory.Exists(path))
        {
            var di = new DirectoryInfo(path);
            var fileCount = di.EnumerateFiles("*", SearchOption.TopDirectoryOnly).Count();
            var dirCount  = di.EnumerateDirectories("*", SearchOption.TopDirectoryOnly).Count();
            if (IsJson(format))
            {
                return ToolHelpers.JsonResult(new
                {
                    type = "directory",
                    path = di.FullName,
                    files = fileCount,
                    subdirs = dirCount,
                    created = di.CreationTime.ToString("o"),
                    modified = di.LastWriteTime.ToString("o"),
                    attributes = di.Attributes.ToString(),
                });
            }
            return ToolHelpers.TextResult($"Type:         Directory\n" +
                   $"Path:         {di.FullName}\n" +
                   $"Files:        {fileCount:N0}\n" +
                   $"Subdirs:      {dirCount:N0}\n" +
                   $"Created:      {di.CreationTime:yyyy-MM-dd HH:mm:ss}\n" +
                   $"Modified:     {di.LastWriteTime:yyyy-MM-dd HH:mm:ss}\n" +
                   $"Attributes:   {di.Attributes}");
        }
        return IsJson(format)
            ? ToolHelpers.JsonResult(new { type = "missing", path })
            : ToolHelpers.TextResult($"Path not found: {path}");
    }

    private static bool IsHidden(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            return (attrs & FileAttributes.Hidden) != 0;
        }
        catch
        {
            return false;
        }
    }

    private static Encoding GetEncoding(string enc) =>
        enc.ToLowerInvariant() switch
        {
            "utf8" or "utf-8"   => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            "utf16" or "utf-16" => Encoding.Unicode,
            "ascii"             => Encoding.ASCII,
            "latin1"            => Encoding.Latin1,
            _ => Encoding.UTF8,
        };
}
