using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using ByteHop.Core.Naming;

namespace ByteHop.Core.Settings;

/// <summary>Loads and saves <see cref="DeviceSettings"/> as JSON.</summary>
public sealed class SettingsStore
{
    private readonly string _path;

    public SettingsStore(string path)
    {
        _path = path;
    }

    /// <summary>
    /// Loads the settings, or creates them on the first start: a new device id, a random name and the
    /// system language if it is German or English, otherwise English. Anything filled in is saved.
    /// </summary>
    public DeviceSettings LoadOrCreate(CultureInfo? systemCulture = null)
    {
        var settings = Load() ?? new DeviceSettings();
        var changed = false;

        if (string.IsNullOrWhiteSpace(settings.DeviceId))
        {
            settings.DeviceId = Guid.NewGuid().ToString("N")[..12];
            changed = true;
        }

        if (settings.DeviceKey is not { Length: > 0 })
        {
            settings.DeviceKey = Connection.DeviceKey.Create();
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(settings.GeneratedName))
        {
            settings.GeneratedName = DeviceNameGenerator.Generate();
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(settings.Language))
        {
            settings.Language = PickLanguage(systemCulture ?? CultureInfo.CurrentUICulture);
            changed = true;
        }

        if (changed)
        {
            Save(settings);
        }

        return settings;
    }

    public void Save(DeviceSettings settings)
    {
        var folder = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        var temporary = _path + ".tmp";
        var json = JsonSerializer.Serialize(settings, CoreJsonContext.Default.DeviceSettings);
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(temporary, json);
        }
        else
        {
            // Holds the private device key: readable for the own user only, as with ~/.ssh. The rights are only set
            // on a new file, so one left over from a crash goes first.
            File.Delete(temporary);
            using var stream = new FileStream(temporary, new FileStreamOptions
            {
                Mode = FileMode.Create, Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
            using var writer = new StreamWriter(stream);
            writer.Write(json);
        }

        File.Move(temporary, _path, overwrite: true);
    }

    internal static string PickLanguage(CultureInfo culture) =>
        culture.TwoLetterISOLanguageName is "de" ? "de" : "en";

    private DeviceSettings? Load()
    {
        if (!File.Exists(_path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(_path), CoreJsonContext.Default.DeviceSettings);
        }
        catch (JsonException)
        {
            // A damaged file must not keep the app from starting; it is replaced on the next save.
            return null;
        }
    }
}
