using System.Text.Json;
using System.Text.Json.Serialization;

namespace MultiConverter.Models;

public enum TimeOffsetUnit
{
    Seconds = 0,
    Minutes,
    Hours,
    Days,
    Months,
    Years
}

public enum AttributeAction
{
    NoChange = 0,
    Set,
    Clear
}

public enum TimeField
{
    Created = 0,
    Modified,
    Accessed
}

public sealed class TimestampRule
{
    public bool DateEnabled { get; set; } = true;
    public bool TimeEnabled { get; set; } = true;
    public string Date { get; set; } = DateTime.Now.ToString("yyyy-MM-dd");
    public string Time { get; set; } = DateTime.Now.ToString("HH:mm:ss");
    public bool AddEnabled { get; set; }
    public int AddAmount { get; set; } = 5;
    public TimeOffsetUnit AddUnit { get; set; } = TimeOffsetUnit.Hours;

    public DateTime GetCombinedDateTime()
    {
        DateTime datePart = DateTime.TryParseExact(
            Date,
            "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None,
            out DateTime d)
            ? d.Date
            : DateTime.Today;

        TimeSpan timePart = TimeSpan.TryParseExact(
            Time,
            @"hh\:mm\:ss",
            System.Globalization.CultureInfo.InvariantCulture,
            out TimeSpan t)
            ? t
            : DateTime.Now.TimeOfDay;

        return datePart.Add(timePart);
    }

    public void SetFromDateTime(DateTime dt)
    {
        Date = dt.ToString("yyyy-MM-dd");
        Time = dt.ToString("HH:mm:ss");
    }
}

public sealed class FileTimeSettings
{
    public TimestampRule Created { get; set; } = new();
    public TimestampRule Modified { get; set; } = new();
    public TimestampRule Accessed { get; set; } = new();

    public bool UseGmt { get; set; }
    public bool SequenceMode { get; set; }

    public bool CopyTimeEnabled { get; set; }
    public TimeField CopySource { get; set; } = TimeField.Modified;
    public bool CopyToCreated { get; set; } = true;
    public bool CopyToModified { get; set; }
    public bool CopyToAccessed { get; set; } = true;

    public AttributeAction Archive { get; set; } = AttributeAction.NoChange;
    public AttributeAction ReadOnly { get; set; } = AttributeAction.NoChange;
    public AttributeAction Temporary { get; set; } = AttributeAction.NoChange;
    public AttributeAction Hidden { get; set; } = AttributeAction.NoChange;
    public AttributeAction System { get; set; } = AttributeAction.NoChange;
}

public static class FileTimeSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string LastSettingsPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "MultiConverter",
        "file_time_settings.json");

    public static FileTimeSettings LoadLast()
    {
        try
        {
            if (File.Exists(LastSettingsPath))
                return LoadFromFile(LastSettingsPath);
        }
        catch
        {
            // Fall back to default settings if corrupted or unreadable
        }

        return new FileTimeSettings();
    }

    public static void SaveLast(FileTimeSettings settings)
    {
        try
        {
            SaveToFile(LastSettingsPath, settings);
        }
        catch
        {
            // Ignore write failures for auto-saved last settings
        }
    }

    public static FileTimeSettings LoadFromFile(string path)
    {
        string json = File.ReadAllText(path);
        FileTimeSettings? settings = JsonSerializer.Deserialize<FileTimeSettings>(json, JsonOptions);
        if (settings is null)
            throw new InvalidDataException("설정 파일을 읽을 수 없습니다.");

        settings.Created ??= new TimestampRule();
        settings.Modified ??= new TimestampRule();
        settings.Accessed ??= new TimestampRule();
        return settings;
    }

    public static void SaveToFile(string path, FileTimeSettings settings)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(path, json);
    }
}
