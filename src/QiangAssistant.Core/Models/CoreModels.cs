namespace QiangAssistant.Core;

/// <summary>统一 Target 类型：所有「叶片」选择出的对象都归一化为 TargetContext。</summary>
public enum TargetType
{
    File,
    Folder,
    Window,
    UiElement,
    BrowserElement,
    ScreenRegion,
}

public enum RiskLevel
{
    Low = 0,
    Medium = 1,
    High = 2,
    Critical = 3,
}

/// <summary>物理屏幕坐标矩形（像素）。</summary>
public readonly record struct RectI(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;
    public bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;
    public override string ToString() => $"({X},{Y}) {Width}x{Height}";
}
