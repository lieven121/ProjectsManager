using System.Text;

namespace ProjectsManager.Core;

public static class FileUtil
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Writes to a temp file in the same folder, then swaps it in, so a crash never leaves half a file.</summary>
    public static void WriteAllTextAtomic(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, text, Utf8NoBom);
        if (File.Exists(path)) File.Replace(temp, path, destinationBackupFileName: null, ignoreMetadataErrors: true);
        else File.Move(temp, path);
    }

    /// <summary>Turns any text into a safe single file or folder name.</summary>
    public static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var c in name.Trim()) sb.Append(Array.IndexOf(invalid, c) >= 0 ? '-' : c);
        var result = sb.ToString().Trim('.', ' ');
        return result.Length == 0 ? "untitled" : result;
    }
}
