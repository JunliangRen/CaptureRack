using System.Text.Json;

namespace CaptureRack.Core.Settings;

// Each host owns its profile schema, including validation and migration of provider-specific fields.
public sealed class SettingsFile<TSettings>(string path, Func<JsonElement, TSettings> readProfile,
    Func<TSettings, string>? writeProfile = null)
    where TSettings : DesktopPreferences, new()
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, NewLine = "\r\n" };
    private readonly string filePath = Path.GetFullPath(path);

    public TSettings Load()
    {
        FileStream stream;
        try
        {
            stream = File.OpenRead(filePath);
        }
        catch (FileNotFoundException)
        {
            return new();
        }
        catch (DirectoryNotFoundException)
        {
            return new();
        }
        using (stream)
            return Read(stream);
    }

    public TSettings Read(Stream stream)
    {
        using var document = JsonDocument.Parse(stream);
        return readProfile(document.RootElement);
    }

    public string Serialize(TSettings settings) => writeProfile is null
        ? JsonSerializer.Serialize(settings, JsonOptions) + "\r\n"
        : writeProfile(settings);

    public void Save(TSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var temporary = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, Serialize(settings));
            File.Move(temporary, filePath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
