using System;
using System.Collections.Generic;
using System.IO;

public static class AssetCatalog
{
    public static string Root { get; private set; }

    public static int Zoom = 2;

    public static void Init()
    {
        Root = Path.Combine(AppContext.BaseDirectory, "assets");
        if (!Directory.Exists(Path.Combine(Root, "files")))
            throw new DirectoryNotFoundException("Can thu muc assets/files nam canh file exe: " + Root);
    }

    private static string ResolveFile(string path)
    {
        if (path == null) return null;
        string key = path.Trim().Replace('\\', '/').TrimStart('/');
        if (key.Length == 0 || HasTraversalSegment(key) || key.IndexOf(':') >= 0) return null;

        string resolved = ResolveKey(key);
        if (resolved != null || key.StartsWith("res/", StringComparison.OrdinalIgnoreCase)) return resolved;
        resolved = ResolveKey("res/x" + Zoom + "/" + key);
        if (resolved != null) return resolved;
        resolved = ResolveKey("res/" + key);
        if (resolved != null) return resolved;
        return ResolveKey("res/x1/" + key);
    }

    private static bool HasTraversalSegment(string key)
    {
        int start = 0;
        for (int i = 0; i <= key.Length; i++)
        {
            if (i != key.Length && key[i] != '/') continue;
            int length = i - start;
            if (length == 1 && key[start] == '.') return true;
            if (length == 2 && key[start] == '.' && key[start + 1] == '.') return true;
            start = i + 1;
        }
        return false;
    }

    private static string ResolveKey(string key)
    {
        string normalized = key.Replace('/', Path.DirectorySeparatorChar);
        string basePath = Path.Combine(Root, "files", normalized);
        if (key.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            string compact = Path.ChangeExtension(basePath, ".cpx");
            if (File.Exists(compact)) return "files/" + key[..^4] + ".cpx";
        }
        if (File.Exists(basePath)) return "files/" + key;

        if (Path.GetExtension(key).Length != 0) return null;
        bool wav = key.StartsWith("res/sound/", StringComparison.OrdinalIgnoreCase) ||
            key.StartsWith("res/music/", StringComparison.OrdinalIgnoreCase);
        string wavPath = basePath + ".wav";
        if (wav && File.Exists(wavPath)) return "files/" + key + ".wav";
        if (File.Exists(basePath + ".cpx")) return "files/" + key + ".cpx";
        if (File.Exists(basePath + ".png")) return "files/" + key + ".png";
        if (!wav && File.Exists(wavPath)) return "files/" + key + ".wav";
        return null;
    }

    private static byte[] Load(string path, string tag)
    {
        string rel = ResolveFile(path);
        if (rel == null)
        {
            return null;
        }
        try
        {
            return File.ReadAllBytes(Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static byte[] LoadImageBytes(string path) { return PresentationState.Active ? Load(path, "IMG") : null; }

    internal static string ImageFilePath(string path)
    {
        if (!PresentationState.Active) return null;
        return DataFilePath(path);
    }
    internal static string DataFilePath(string path)
    {
        if (Root == null) return null;
        string relative = ResolveFile(path);
        return relative == null ? null : Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
    }

    public static byte[] LoadDataBytes(string path) { return Load(path, "DATA"); }

    public static byte[] LoadAssetFile(string relPath)
    {
        if (!PresentationState.Active && relPath.StartsWith("fonts/", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            string p = Path.Combine(Root, relPath.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(p) ? File.ReadAllBytes(p) : null;
        }
        catch (Exception) { return null; }
    }
}
