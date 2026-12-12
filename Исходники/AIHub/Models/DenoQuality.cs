namespace AIHub.Models;

[Flags]
public enum DenoQuality
{
    None = 0,
    Primary = 1,
    Kandinsky = 2,
    Motion = 4,
    Background = 8,
    DenseFinish = 16,
    LightDetail = 32
}
