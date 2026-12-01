namespace RoomKit.Tests;

/// <summary>A <see cref="TheoryAttribute"/> that is skipped on Windows, which has no <c>/bin/sh</c>.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class UnixTheoryAttribute : TheoryAttribute
{
    public UnixTheoryAttribute()
    {
        Skip = OperatingSystem.IsWindows() ? "needs /bin/sh, which Windows does not have" : null;
    }
}
