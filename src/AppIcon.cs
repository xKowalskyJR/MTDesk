namespace MTDesk;

public static class AppIcon
{
    public static Icon? Value { get; } =
        Environment.ProcessPath is { } path ? Icon.ExtractAssociatedIcon(path) : null;
}