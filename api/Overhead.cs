namespace OpenKogama.Api;

[Flags]
public enum Overhead
{
    None = 0,
    Name = 1,
    Health = 2,
    Marker = 4,
    Badge = 8,
    All = Name | Health | Marker | Badge,
}
