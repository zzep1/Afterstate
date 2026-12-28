namespace Afterstate.Core;

// Coordinates are physical pixels relative to the monitor's usable desktop.
// Never store a live HWND or a process id in a session.
public sealed record WorkArea(string Device, int Width, int Height)
{
    internal bool Valid => !string.IsNullOrWhiteSpace(Device) && Device.Length <= 128 &&
        !Device.Any(char.IsControl) && Width is > 0 and <= 65536 && Height is > 0 and <= 65536;
}

public sealed record WindowLayout(WorkArea Area, int X, int Y, int Width, int Height, bool Maximized = false)
{
    public bool IsValid() => Area is { Valid: true } && X >= 0 && Y >= 0 &&
        Width > 0 && Height > 0 && X <= Area.Width - Width && Y <= Area.Height - Height;

    public static WindowLayout Fit(WorkArea area, int x, int y, int width, int height, bool maximized = false)
    {
        if (area is not { Valid: true } || width <= 0 || height <= 0)
            throw new InvalidDataException("Проверьте размеры экрана и окна.");
        width = Math.Min(width, area.Width);
        height = Math.Min(height, area.Height);
        return new(area, Math.Clamp(x, 0, area.Width - width), Math.Clamp(y, 0, area.Height - height),
            width, height, maximized);
    }

    // Scale both edges independently to keep adjacent windows aligned on odd-sized screens.
    public WindowLayout On(WorkArea area)
    {
        if (!IsValid() || area is not { Valid: true })
            throw new InvalidDataException("Проверьте сохранённое расположение.");
        if (area == Area) return this;
        int Horizontal(int x) => (int)Math.Round((double)x * area.Width / Area.Width);
        int Vertical(int y) => (int)Math.Round((double)y * area.Height / Area.Height);
        int left = Horizontal(X), top = Vertical(Y);
        return Fit(area, left, top, Math.Max(1, Horizontal(X + Width) - left),
            Math.Max(1, Vertical(Y + Height) - top), Maximized);
    }

    public string SizeText() => Maximized ? "Развёрнуто" : $"{Width} × {Height}";
}
