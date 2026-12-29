using System.Text.Json;

namespace MultiConverter.Services;

public sealed class SavedWindowBounds
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool IsMaximized { get; set; }
}

/// <summary>
/// Persists and safely restores Form size, position, and maximized state across sessions.
/// </summary>
public static class WindowBoundsStore
{
    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "MultiConverter",
        "window_bounds.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static void Attach(Form form, string key)
    {
        form.Load += (_, _) => Restore(form, key);
        form.FormClosing += (_, _) => Save(form, key);
    }

    public static void Restore(Form form, string key)
    {
        try
        {
            Dictionary<string, SavedWindowBounds> all = LoadAll();
            if (!all.TryGetValue(key, out SavedWindowBounds? saved) || saved is null)
                return;

            int minW = Math.Max(200, form.MinimumSize.Width);
            int minH = Math.Max(150, form.MinimumSize.Height);
            int w = Math.Max(minW, saved.Width);
            int h = Math.Max(minH, saved.Height);
            var target = new Rectangle(saved.X, saved.Y, w, h);

            if (IsVisibleOnAnyScreen(target))
            {
                form.StartPosition = FormStartPosition.Manual;
                form.Bounds = target;
            }
            else if (w > 0 && h > 0)
            {
                // Monitor configuration changed: keep saved size, center on primary screen
                form.Size = new Size(w, h);
                form.CenterToScreenSafe();
            }

            if (saved.IsMaximized)
                form.WindowState = FormWindowState.Maximized;
        }
        catch
        {
            // Ignore corrupted settings gracefully
        }
    }

    public static void Save(Form form, string key)
    {
        try
        {
            Rectangle bounds = form.WindowState == FormWindowState.Normal
                ? form.Bounds
                : form.RestoreBounds;

            if (bounds.Width < 100 || bounds.Height < 100)
                return;

            Dictionary<string, SavedWindowBounds> all = LoadAll();
            all[key] = new SavedWindowBounds
            {
                X = bounds.X,
                Y = bounds.Y,
                Width = bounds.Width,
                Height = bounds.Height,
                IsMaximized = form.WindowState == FormWindowState.Maximized
            };

            string? dir = Path.GetDirectoryName(StorePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(StorePath, JsonSerializer.Serialize(all, JsonOptions));
        }
        catch
        {
            // Ignore write errors gracefully
        }
    }

    private static bool IsVisibleOnAnyScreen(Rectangle bounds)
    {
        foreach (Screen screen in Screen.AllScreens)
        {
            Rectangle intersection = Rectangle.Intersect(screen.WorkingArea, bounds);
            if (intersection.Width >= 100 && intersection.Height >= 60)
                return true;
        }
        return false;
    }

    private static void CenterToScreenSafe(this Form form)
    {
        Rectangle area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        int x = area.Left + Math.Max(0, (area.Width - form.Width) / 2);
        int y = area.Top + Math.Max(0, (area.Height - form.Height) / 2);
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(x, y);
    }

    private static Dictionary<string, SavedWindowBounds> LoadAll()
    {
        if (!File.Exists(StorePath))
            return new Dictionary<string, SavedWindowBounds>(StringComparer.OrdinalIgnoreCase);

        try
        {
            string json = File.ReadAllText(StorePath);
            return JsonSerializer.Deserialize<Dictionary<string, SavedWindowBounds>>(json, JsonOptions)
                ?? new Dictionary<string, SavedWindowBounds>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, SavedWindowBounds>(StringComparer.OrdinalIgnoreCase);
        }
    }
}
