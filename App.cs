using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace VfToVo;

public static class App
{
    [STAThread]
    public static int Main(string[] arguments)
    {
        if (arguments.Length == 2)
        {
            try
            {
                var converter = new MediaConverter();
                var media = converter.InspectAsync(arguments[0]).GetAwaiter().GetResult();
                converter.ConvertAsync(media, arguments[1], media.DefaultAudio, media.DefaultSubtitle).GetAwaiter().GetResult();
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error.Message);
                return 1;
            }
        }
        if (arguments.Length > 2) return 2;
        // Native Windows 11 look (Fluent), following the system light/dark setting.
#pragma warning disable WPF0001
        var application = new Application { ThemeMode = ThemeMode.System };
#pragma warning restore WPF0001
        return application.Run(new MainWindow(arguments.FirstOrDefault() ?? FindLatestDownloadedVideo()));
    }

    public static string? FindLatestDownloadedVideo(string? directory = null)
    {
        try
        {
            if (directory is null)
            {
                using var folders = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
                var downloads = folders?.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") as string;
                directory = string.IsNullOrWhiteSpace(downloads)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
                    : Environment.ExpandEnvironmentVariables(downloads);
            }
            if (!Directory.Exists(directory)) return null;
            string[] extensions = [".mkv", ".mp4", ".avi", ".mov", ".m4v", ".ts", ".webm", ".wmv", ".mpg", ".mpeg", ".m2ts"];
            return new DirectoryInfo(directory).EnumerateFiles()
                .Where(file => extensions.Contains(file.Extension, StringComparer.OrdinalIgnoreCase))
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .ThenBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault()?.FullName;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }
}