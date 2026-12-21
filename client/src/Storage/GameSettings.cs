using System;
using System.Globalization;
using System.IO;
using System.Text;

public sealed class GameSettings
{
    public int Width = 1024;
    public int Height = 600;
    public int Zoom;
    public int Volume = 0;
    public int ServerIndex = -1;
}

public static class SettingsStore
{
    private const string FileName = "settings.ini";

    private static string SettingsPath
    {
        get => Path.Combine(AppDataPaths.Root, FileName);
    }

    public static GameSettings Load()
    {
        GameSettings settings = new GameSettings();
        string path = SettingsPath;
        if (!File.Exists(path))
            return settings;

        string[] lines;
        try
        {
            lines = File.ReadAllLines(path, Encoding.UTF8);
        }
        catch (IOException)
        {
            return settings;
        }
        catch (UnauthorizedAccessException)
        {
            return settings;
        }

        foreach (string line in lines)
        {
            int separator = line.IndexOf('=');
            if (separator <= 0)
                continue;

            string key = line.Substring(0, separator).Trim();
            string value = line.Substring(separator + 1).Trim();
            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
                continue;

            switch (key)
            {
                case "width": settings.Width = number; break;
                case "height": settings.Height = number; break;
                case "zoom": settings.Zoom = number; break;
                case "volume": settings.Volume = number; break;
                case "server": settings.ServerIndex = number; break;
            }
        }

        if (!((settings.Width == 720 && settings.Height == 320)
            || (settings.Width == 1024 && settings.Height == 600)))
        {
            settings.Width = 1024;
            settings.Height = 600;
        }

        if (settings.Zoom < 0 || settings.Zoom > 4) settings.Zoom = 0;
        if (settings.Volume < 0) settings.Volume = 0;
        if (settings.Volume > 100) settings.Volume = 100;
        if (settings.ServerIndex < -1 || settings.ServerIndex > 255) settings.ServerIndex = -1;
        return settings;
    }

    public static void Save(GameSettings settings)
    {
        if (settings == null)
            throw new ArgumentNullException(nameof(settings));

        string path = SettingsPath;
        string directory = Path.GetDirectoryName(path);
        Directory.CreateDirectory(directory);

        string temporaryPath = path + "." + Environment.ProcessId + ".tmp";
        string[] lines =
        {
            "width=" + settings.Width.ToString(CultureInfo.InvariantCulture),
            "height=" + settings.Height.ToString(CultureInfo.InvariantCulture),
            "zoom=" + settings.Zoom.ToString(CultureInfo.InvariantCulture),
            "volume=" + settings.Volume.ToString(CultureInfo.InvariantCulture),
            "server=" + settings.ServerIndex.ToString(CultureInfo.InvariantCulture)
        };

        try
        {
            File.WriteAllLines(temporaryPath, lines, new UTF8Encoding(false));
            File.Move(temporaryPath, path, true);
        }
        catch (IOException)
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); } catch { }
        }
        catch (UnauthorizedAccessException)
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); } catch { }
        }
    }

    public static void SaveResolution(bool smallScreen)
    {
        GameSettings settings = Load();
        settings.Width = smallScreen ? 720 : 1024;
        settings.Height = smallScreen ? 320 : 600;
        Save(settings);
    }

    public static void SaveZoom(int zoom)
    {
        GameSettings settings = Load();
        settings.Zoom = zoom < 1 || zoom > 4 ? 0 : zoom;
        Save(settings);
    }

    public static int ResolveInitialVolume()
    {
        if (ModKit.ModConfig.ManagedMode && !ModKit.ModConfig.GetExtraBool("enableSound", false))
            return 0;
        return Load().Volume;
    }

    public static void SaveVolume(int volume)
    {
        GameSettings settings = Load();
        settings.Volume = volume < 0 ? 0 : volume > 100 ? 100 : volume;
        Save(settings);
    }

    public static void SaveServerIndex(int serverIndex)
    {
        int clamped = serverIndex < -1 || serverIndex > 255 ? -1 : serverIndex;
        if (ModKit.ModConfig.ManagedMode)
        {
            Rms.saveRMSInt(ServerListScreen.RMS_svselect, clamped);
            return;
        }
        GameSettings settings = Load();
        settings.ServerIndex = clamped;
        Save(settings);
        Rms.saveRMSInt(ServerListScreen.RMS_svselect, settings.ServerIndex);
    }

    public static int LoadServerIndex()
    {
        sbyte[] saved = Rms.loadRMS(ServerListScreen.RMS_svselect);
        if (saved != null && saved.Length == 1 && saved[0] >= -1)
            return saved[0];
        return Load().ServerIndex;
    }
}
