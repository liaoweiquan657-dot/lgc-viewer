using System.IO;
using System.Text.Json;
using LgcViewer.Core;

namespace LgcViewer.App;

internal static class ScreenshotHotkeySettingsStore
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LgcViewer",
        "settings.json");

    public static ScreenshotHotkeyPreferences Load()
    {
        try
        {
            if (!File.Exists(SettingsPath))
            {
                return ScreenshotHotkeyPreferences.Default;
            }

            var settings = JsonSerializer.Deserialize<ScreenshotHotkeyPreferences>(
                File.ReadAllText(SettingsPath));
            return settings?.Normalize() ?? ScreenshotHotkeyPreferences.Default;
        }
        catch (JsonException)
        {
            return ScreenshotHotkeyPreferences.Default;
        }
        catch (IOException)
        {
            return ScreenshotHotkeyPreferences.Default;
        }
        catch (UnauthorizedAccessException)
        {
            return ScreenshotHotkeyPreferences.Default;
        }
    }

    public static void Save(ScreenshotHotkeyPreferences preferences)
    {
        var directory = Path.GetDirectoryName(SettingsPath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = SettingsPath + ".tmp";
        File.WriteAllText(
            temporaryPath,
            JsonSerializer.Serialize(preferences.Normalize(), new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporaryPath, SettingsPath, overwrite: true);
    }
}
