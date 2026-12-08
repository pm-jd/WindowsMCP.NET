using System.Text.Json;
using WindowsMcpNet.Tools;
using WindowsMcpNet.Tests.TestSupport;
using Xunit;

namespace WindowsMcpNet.Tests.Tools;

public class FileSystemToolsTests : IDisposable
{
    private readonly string _tempDir;

    public FileSystemToolsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"wmcp_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void WriteAndRead_RoundTrips()
    {
        var filePath = Path.Combine(_tempDir, "test.txt");
        FileSystemTools.FileSystem(FileSystemMode.Write, filePath, content: "Hello World");
        var result = FileSystemTools.FileSystem(FileSystemMode.Read, filePath).Text();
        Assert.Equal("Hello World", result);
    }

    [Fact]
    public void Write_Append()
    {
        var filePath = Path.Combine(_tempDir, "append.txt");
        FileSystemTools.FileSystem(FileSystemMode.Write, filePath, content: "Line1");
        FileSystemTools.FileSystem(FileSystemMode.Write, filePath, content: "\nLine2", append: true);
        var result = FileSystemTools.FileSystem(FileSystemMode.Read, filePath).Text();
        Assert.Equal("Line1\nLine2", result);
    }

    [Fact]
    public void List_ShowsFilesAndDirs()
    {
        File.WriteAllText(Path.Combine(_tempDir, "a.txt"), "");
        Directory.CreateDirectory(Path.Combine(_tempDir, "subdir"));
        var result = FileSystemTools.FileSystem(FileSystemMode.List, _tempDir).Text();
        Assert.Contains("subdir", result);
        Assert.Contains("a.txt", result);
    }

    [Fact]
    public void Copy_CopiesFile()
    {
        var src = Path.Combine(_tempDir, "src.txt");
        var dst = Path.Combine(_tempDir, "dst.txt");
        File.WriteAllText(src, "copy me");
        FileSystemTools.FileSystem(FileSystemMode.Copy, src, destination: dst);
        Assert.True(File.Exists(dst));
        Assert.Equal("copy me", File.ReadAllText(dst));
    }

    [Fact]
    public void Delete_RemovesFile()
    {
        var filePath = Path.Combine(_tempDir, "delete_me.txt");
        File.WriteAllText(filePath, "");
        FileSystemTools.FileSystem(FileSystemMode.Delete, filePath);
        Assert.False(File.Exists(filePath));
    }

    [Fact]
    public void Delete_DirectoryWithReadOnlyContent_RemovesIt()
    {
        var dir = Path.Combine(_tempDir, "ro_tree");
        var sub = Directory.CreateDirectory(Path.Combine(dir, "sub")).FullName;
        var file = Path.Combine(sub, "locked.txt");
        File.WriteAllText(file, "x");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        File.SetAttributes(sub, FileAttributes.Directory | FileAttributes.ReadOnly);

        var result = FileSystemTools.FileSystem(FileSystemMode.Delete, dir);

        Assert.True(result.IsError is not true, result.Text());
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void Delete_DirectoryWithJunction_DeletesOnlyTheLink()
    {
        // The junction's target lies outside the deleted tree and holds a read-only file:
        // clearing read-only attributes must not walk into it, and deleting must not remove it.
        var target = Directory.CreateDirectory(Path.Combine(_tempDir, "target")).FullName;
        var targetFile = Path.Combine(target, "keep.txt");
        File.WriteAllText(targetFile, "keep");
        File.SetAttributes(targetFile, FileAttributes.ReadOnly);

        var dir = Directory.CreateDirectory(Path.Combine(_tempDir, "with_junction")).FullName;
        var roFile = Path.Combine(dir, "locked.txt");
        File.WriteAllText(roFile, "x");
        File.SetAttributes(roFile, FileAttributes.ReadOnly);
        var link = Path.Combine(dir, "link");
        CreateJunction(link, target);

        var result = FileSystemTools.FileSystem(FileSystemMode.Delete, dir);

        Assert.True(result.IsError is not true, result.Text());
        Assert.False(Directory.Exists(dir));
        Assert.True(File.Exists(targetFile));
        Assert.True(File.GetAttributes(targetFile).HasFlag(FileAttributes.ReadOnly));
    }

    private static void CreateJunction(string link, string target)
    {
        // mklink /J needs no privilege (unlike symbolic links).
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{link}\" \"{target}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        p.WaitForExit();
        Assert.True(Directory.Exists(link), "junction could not be created");
        Assert.True(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint));
    }

    [Fact]
    public void Search_FindsFiles()
    {
        File.WriteAllText(Path.Combine(_tempDir, "match.cs"), "");
        File.WriteAllText(Path.Combine(_tempDir, "other.txt"), "");
        var result = FileSystemTools.FileSystem(FileSystemMode.Search, _tempDir, pattern: "*.cs").Text();
        Assert.Contains("match.cs", result);
        Assert.DoesNotContain("other.txt", result);
    }

    [Fact]
    public void Info_ReturnsFileDetails()
    {
        var filePath = Path.Combine(_tempDir, "info.txt");
        File.WriteAllText(filePath, "12345");
        var result = FileSystemTools.FileSystem(FileSystemMode.Info, filePath).Text();
        Assert.Contains("5", result);
        Assert.Contains("info.txt", result);
    }

    [Fact]
    public void Copy_Directory_CopiesRecursively()
    {
        var srcDir = Path.Combine(_tempDir, "srcdir");
        Directory.CreateDirectory(Path.Combine(srcDir, "sub"));
        File.WriteAllText(Path.Combine(srcDir, "a.txt"), "aaa");
        File.WriteAllText(Path.Combine(srcDir, "sub", "b.txt"), "bbb");

        var dstDir = Path.Combine(_tempDir, "dstdir");
        var result = FileSystemTools.FileSystem(FileSystemMode.Copy, srcDir, destination: dstDir).Text();

        Assert.Contains("Copied", result);
        Assert.True(File.Exists(Path.Combine(dstDir, "a.txt")));
        Assert.True(File.Exists(Path.Combine(dstDir, "sub", "b.txt")));
        Assert.Equal("bbb", File.ReadAllText(Path.Combine(dstDir, "sub", "b.txt")));
        Assert.True(Directory.Exists(srcDir)); // source still exists after copy
    }

    [Fact]
    public void Move_Directory_MovesRecursively()
    {
        var srcDir = Path.Combine(_tempDir, "movesrc");
        Directory.CreateDirectory(srcDir);
        File.WriteAllText(Path.Combine(srcDir, "f.txt"), "move me");

        var dstDir = Path.Combine(_tempDir, "movedst");
        var result = FileSystemTools.FileSystem(FileSystemMode.Move, srcDir, destination: dstDir).Text();

        Assert.Contains("Moved", result);
        Assert.True(File.Exists(Path.Combine(dstDir, "f.txt")));
        Assert.False(Directory.Exists(srcDir));
    }

    [Fact]
    public void Read_NonExistentFile_ReturnsError()
    {
        var result = FileSystemTools.FileSystem(FileSystemMode.Read, Path.Combine(_tempDir, "nope.txt")).Text();
        Assert.StartsWith("[ERROR]", result);
        Assert.Contains("not found", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Copy_NonExistentSource_ReturnsError()
    {
        var result = FileSystemTools.FileSystem(FileSystemMode.Copy,
            Path.Combine(_tempDir, "nope.txt"),
            destination: Path.Combine(_tempDir, "dst.txt")).Text();
        Assert.StartsWith("[ERROR]", result);
    }

    [Fact]
    public void Copy_OverwriteFalse_ExistingDest_ReturnsError()
    {
        var src = Path.Combine(_tempDir, "src.txt");
        var dst = Path.Combine(_tempDir, "dst.txt");
        File.WriteAllText(src, "a");
        File.WriteAllText(dst, "b");
        var result = FileSystemTools.FileSystem(FileSystemMode.Copy, src, destination: dst, overwrite: false).Text();
        Assert.StartsWith("[ERROR]", result);
        Assert.Contains("exist", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReadBase64_ReturnsBinaryAsBase64()
    {
        var filePath = Path.Combine(_tempDir, "binary.bin");
        byte[] data = { 0x00, 0xFF, 0x42, 0x89, 0xAB };
        File.WriteAllBytes(filePath, data);

        var result = FileSystemTools.FileSystem(FileSystemMode.ReadBase64, filePath).Text();
        var decoded = Convert.FromBase64String(result);
        Assert.Equal(data, decoded);
    }

    [Fact]
    public void WriteBase64_WritesDecodedBytes()
    {
        var filePath = Path.Combine(_tempDir, "output.bin");
        byte[] data = { 0xDE, 0xAD, 0xBE, 0xEF };
        var b64 = Convert.ToBase64String(data);

        FileSystemTools.FileSystem(FileSystemMode.WriteBase64, filePath, content: b64);

        Assert.Equal(data, File.ReadAllBytes(filePath));
    }

    [Fact]
    public void ReadBase64_LargeFile_ReturnsError()
    {
        var filePath = Path.Combine(_tempDir, "large.bin");
        File.WriteAllBytes(filePath, new byte[2_000_000]);

        var result = FileSystemTools.FileSystem(FileSystemMode.ReadBase64, filePath).Text();
        Assert.StartsWith("[ERROR]", result);
        Assert.Contains("too large", result, StringComparison.OrdinalIgnoreCase);
    }

    // --- format=json + pagination ---

    [Fact]
    public void List_FormatJson_ReturnsParseableEnvelope()
    {
        File.WriteAllText(Path.Combine(_tempDir, "a.txt"), "");
        Directory.CreateDirectory(Path.Combine(_tempDir, "sub"));

        var result = FileSystemTools.FileSystem(FileSystemMode.List, _tempDir, format: OutputFormat.Json).Text();

        using var doc = JsonDocument.Parse(result);
        var root = doc.RootElement;
        Assert.Equal(_tempDir, root.GetProperty("path").GetString());
        Assert.True(root.GetProperty("items").GetArrayLength() >= 2);
        Assert.False(root.GetProperty("has_more").GetBoolean());
        Assert.Equal(0, root.GetProperty("offset").GetInt32());
    }

    [Fact]
    public void List_LimitAndOffset_ReportsHasMoreAndNextOffset()
    {
        for (int i = 0; i < 5; i++)
            File.WriteAllText(Path.Combine(_tempDir, $"file{i:D2}.txt"), "");

        var result = FileSystemTools.FileSystem(FileSystemMode.List, _tempDir, limit: 2, offset: 0, format: OutputFormat.Json).Text();

        using var doc = JsonDocument.Parse(result);
        var root = doc.RootElement;
        Assert.Equal(2, root.GetProperty("count").GetInt32());
        Assert.True(root.GetProperty("has_more").GetBoolean());
        Assert.Equal(2, root.GetProperty("next_offset").GetInt32());
    }

    [Fact]
    public void List_OffsetSkipsEntries()
    {
        for (int i = 0; i < 3; i++)
            File.WriteAllText(Path.Combine(_tempDir, $"file{i:D2}.txt"), "");

        var result = FileSystemTools.FileSystem(FileSystemMode.List, _tempDir, limit: 10, offset: 2, format: OutputFormat.Json).Text();

        using var doc = JsonDocument.Parse(result);
        var items = doc.RootElement.GetProperty("items");
        Assert.Equal(1, items.GetArrayLength());
        Assert.Contains("file02.txt", items[0].GetProperty("path").GetString()!);
    }

    [Fact]
    public void List_MarkdownFooter_ShowsPaginationHint()
    {
        for (int i = 0; i < 5; i++)
            File.WriteAllText(Path.Combine(_tempDir, $"file{i:D2}.txt"), "");

        var result = FileSystemTools.FileSystem(FileSystemMode.List, _tempDir, limit: 2).Text();
        Assert.Contains("has_more=true", result);
        Assert.Contains("offset=2", result);
    }

    [Fact]
    public void Search_FormatJson_OnlyFiles()
    {
        File.WriteAllText(Path.Combine(_tempDir, "match.cs"), "");
        File.WriteAllText(Path.Combine(_tempDir, "skip.txt"), "");
        Directory.CreateDirectory(Path.Combine(_tempDir, "subdir"));

        var result = FileSystemTools.FileSystem(FileSystemMode.Search, _tempDir, pattern: "*.cs", format: OutputFormat.Json).Text();

        using var doc = JsonDocument.Parse(result);
        var items = doc.RootElement.GetProperty("items");
        Assert.Equal(1, items.GetArrayLength());
        Assert.Contains("match.cs", items[0].GetProperty("path").GetString()!);
    }

    [Fact]
    public void Info_File_FormatJson_HasSize()
    {
        var filePath = Path.Combine(_tempDir, "data.txt");
        File.WriteAllText(filePath, "hello");

        var result = FileSystemTools.FileSystem(FileSystemMode.Info, filePath, format: OutputFormat.Json).Text();

        using var doc = JsonDocument.Parse(result);
        Assert.Equal("file", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal(5, doc.RootElement.GetProperty("size").GetInt64());
    }

    [Fact]
    public void Info_Directory_FormatJson_HasFileCount()
    {
        File.WriteAllText(Path.Combine(_tempDir, "x.txt"), "");
        File.WriteAllText(Path.Combine(_tempDir, "y.txt"), "");

        var result = FileSystemTools.FileSystem(FileSystemMode.Info, _tempDir, format: OutputFormat.Json).Text();

        using var doc = JsonDocument.Parse(result);
        Assert.Equal("directory", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("files").GetInt32());
    }

    [Fact]
    public void Info_Missing_FormatJson_ReturnsTypeMissing()
    {
        var result = FileSystemTools.FileSystem(FileSystemMode.Info,
            Path.Combine(_tempDir, "ghost.txt"), format: OutputFormat.Json).Text();

        using var doc = JsonDocument.Parse(result);
        Assert.Equal("missing", doc.RootElement.GetProperty("type").GetString());
    }

    public void Dispose()
    {
        if (!Directory.Exists(_tempDir))
            return;
        foreach (var f in Directory.EnumerateFileSystemEntries(_tempDir, "*", SearchOption.AllDirectories))
        {
            var attrs = File.GetAttributes(f);
            if (attrs.HasFlag(FileAttributes.ReadOnly) && !attrs.HasFlag(FileAttributes.ReparsePoint))
                File.SetAttributes(f, attrs & ~FileAttributes.ReadOnly);
        }
        Directory.Delete(_tempDir, true);
    }
}
