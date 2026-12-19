namespace TarazedCad.Core.Session;

/// <summary>
/// The folder where the program keeps what belongs to this computer and not to a design: preferences, autosaves,
/// the kernel tally, the measured render devices. %AppData%\TarazedCad on Windows, ~/.config/TarazedCad elsewhere.
/// </summary>
/// <remarks>
/// Until v158 the program was called ApexCad and the folder was ...\ApexCad. The first time the new folder is asked
/// for and is not there, what the old one holds is copied across (copied, not moved: an older build beside this
/// one goes on finding its own). A failure to copy is not an error: the program starts with fresh settings.
/// </remarks>
public static class AppFolder
{
    private static readonly object Gate = new();
    private static string? _path;

    public static string Path
    {
        get
        {
            lock (Gate)
            {
                if (_path != null) return _path;
                var root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (string.IsNullOrEmpty(root)) root = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
                string now = System.IO.Path.Combine(root, "TarazedCad"), before = System.IO.Path.Combine(root, "ApexCad");
                try { if (!Directory.Exists(now) && Directory.Exists(before)) Copy(before, now); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                return _path = now;
            }
        }
    }

    private static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, System.IO.Path.Combine(to, System.IO.Path.GetFileName(file)), overwrite: false);
        foreach (var dir in Directory.GetDirectories(from)) Copy(dir, System.IO.Path.Combine(to, System.IO.Path.GetFileName(dir)));
    }
}
