namespace Litectl;

internal static class Problems
{
    // HTTP bodies, raw parser errors and arbitrary exception messages can contain secrets.
    public static string Describe(Exception e) => e switch
    {
        ConfigurationError or ApiError => e.Message,
        OperationCanceledException => "Cancelled or timed out. Check pending actions before retrying.",
        UnauthorizedAccessException => "Permission denied. Check file ownership and access.",
        IOException => "File operation failed. Check disk space, paths and locks.",
        System.ComponentModel.Win32Exception => "A required system command could not be started.",
        _ => $"Unexpected {e.GetType().Name}. No exception contents logged."
    };
}
