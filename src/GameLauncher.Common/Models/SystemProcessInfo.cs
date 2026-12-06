namespace GameLauncher.Common.Models;

public class SystemProcessInfo
{
    public int Pid { get; set; }
    public string Name { get; set; } = string.Empty;
    public double MemoryMb { get; set; }
    public int ThreadCount { get; set; }
    public bool IsResponding { get; set; }
    public string ExecutablePath { get; set; } = string.Empty;
    public string StartTimeText { get; set; } = string.Empty;
}