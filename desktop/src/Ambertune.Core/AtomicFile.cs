namespace Ambertune.Core;

/// <summary>Writes small files so that a crash mid-write never leaves one half written: a temp file first, then a rename.</summary>
internal static class AtomicFile
{
    public static void WriteAllText(string path, string text)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, overwrite: true);
    }
}
