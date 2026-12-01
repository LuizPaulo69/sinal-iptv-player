using System.Diagnostics;
using IptvPlayer.Core;

namespace IptvPlayer.App.Services;

/// <summary>Opens pages in the browser and folders in Explorer. Never throws: a failure only goes to the log.</summary>
public static class Shell
{
    public static void OpenUrl(string url) => Start(new ProcessStartInfo(url) { UseShellExecute = true }, "o navegador");

    public static void OpenFolder(string folder)
    {
        try { Directory.CreateDirectory(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { folder }, UseShellExecute = false }, "a pasta");
    }

    /// <summary>A text file in Notepad, which every Windows has (a .md file may have no program set to open it).</summary>
    public static void OpenTextFile(string path) =>
        Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { path }, UseShellExecute = false }, "o arquivo");

    private static void Start(ProcessStartInfo info, string what)
    {
        try
        {
            using var _ = Process.Start(info);
        }
        catch (Exception e)
        {
            Log.Warn($"Não consegui abrir {what}", e);
        }
    }
}
