using DbxToGPhotos.Core.Models;

namespace DbxToGPhotos.Core.Inventory;

/// <summary>A Dropbox folder with its photo/video statistics.</summary>
public sealed class FolderNode
{
    public required string Path { get; init; }
    public required string Name { get; init; }
    public FolderNode? Parent { get; init; }
    public List<FolderNode> Children { get; } = [];

    /// <summary>Photos/videos directly in this folder (uploadable or not).</summary>
    public List<DropboxFile> Files { get; } = [];

    public int DirectMediaCount => Files.Count(f => f.Kind is MediaKind.Photo or MediaKind.Video);
    public ulong DirectMediaBytes => (ulong)Files.Where(f => f.Kind is MediaKind.Photo or MediaKind.Video).Sum(f => (decimal)f.Size);
    public int DirectUnsupportedCount => Files.Count(f => f.Kind == MediaKind.Unsupported);
    public int DirectSharedCount => Files.Count(f => f.IsShared && f.Kind is MediaKind.Photo or MediaKind.Video);
    public bool HasSharedMedia => DirectSharedCount > 0;

    public int TotalMediaCount => DirectMediaCount + Children.Sum(c => c.TotalMediaCount);
    public ulong TotalMediaBytes => DirectMediaBytes + (ulong)Children.Sum(c => (decimal)c.TotalMediaBytes);

    /// <summary>Count of files by extension, e.g. { "jpg": 120, "mp4": 4 }.</summary>
    public IReadOnlyDictionary<string, int> TypeBreakdown =>
        Files.GroupBy(f => f.Extension).OrderByDescending(g => g.Count()).ToDictionary(g => g.Key, g => g.Count());

    public IEnumerable<FolderNode> SelfAndDescendants()
    {
        yield return this;
        foreach (var c in Children)
            foreach (var d in c.SelfAndDescendants())
                yield return d;
    }
}

/// <summary>Result of scanning Dropbox.</summary>
public sealed class InventoryResult
{
    public required FolderNode Root { get; init; }
    public required int TotalFilesScanned { get; init; }

    /// <summary>Folders that directly contain photos/videos (or unsupported image types), sorted by path.</summary>
    public IReadOnlyList<FolderNode> MediaFolders =>
        Root.SelfAndDescendants().Where(f => f.Files.Count > 0).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();

    public static InventoryResult Build(IEnumerable<DropboxFile> files)
    {
        var root = new FolderNode { Path = "", Name = "Dropbox" };
        var map = new Dictionary<string, FolderNode>(StringComparer.OrdinalIgnoreCase) { [""] = root };
        var scanned = 0;

        foreach (var file in files)
        {
            scanned++;
            if (file.Kind == MediaKind.NotMedia) continue;
            GetOrCreate(file.FolderPath).Files.Add(file);
        }

        // Drop branches that contain no media at all and sort children by name.
        Prune(root);
        return new InventoryResult { Root = root, TotalFilesScanned = scanned };

        FolderNode GetOrCreate(string path)
        {
            if (map.TryGetValue(path, out var node)) return node;
            var idx = path.LastIndexOf('/');
            var parent = GetOrCreate(idx <= 0 ? "" : path[..idx]);
            node = new FolderNode { Path = path, Name = path[(idx + 1)..], Parent = parent };
            parent.Children.Add(node);
            map[path] = node;
            return node;
        }

        static bool Prune(FolderNode n)
        {
            n.Children.RemoveAll(c => !Prune(c));
            n.Children.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            return n.Files.Count > 0 || n.Children.Count > 0;
        }
    }
}
