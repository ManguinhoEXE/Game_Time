using GameLauncher.Common.Models;
using System.Collections.Generic;
using System.Diagnostics;

namespace GameLauncher.Common.Contracts;

public interface IProcessAdminService
{
    IReadOnlyList<SystemProcessInfo> GetProcessesSnapshot();
    bool TryKillProcess(int pid, bool killTree, out string reason);
    bool TrySetPriority(int pid, ProcessPriorityClass priority, out string reason);
}