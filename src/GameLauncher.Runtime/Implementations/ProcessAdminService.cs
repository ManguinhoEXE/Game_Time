using GameLauncher.Common.Contracts;
using GameLauncher.Common.Models;
using GameLauncher.Runtime.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace GameLauncher.Runtime.Implementations;

public class ProcessAdminService : IProcessAdminService
{

    public IReadOnlyList<SystemProcessInfo> GetProcessesSnapshot()
    {
        var list = new List<SystemProcessInfo>();

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                list.Add(new SystemProcessInfo
                {
                    Pid = process.Id,
                    Name = process.ProcessName,
                    MemoryMb = Math.Round(process.WorkingSet64 / (1024d * 1024d), 1),
                    ThreadCount = process.Threads.Count,
                    IsResponding = TryGetResponding(process),
                    ExecutablePath = TryGetProcessPath(process),
                    StartTimeText = TryGetStartTime(process)
                });
            }
            catch
            {
                // Ignorar procesos efímeros o protegidos sin romper el snapshot
            }
        }

        return list
            .OrderByDescending(p => p.MemoryMb)
            .ThenBy(p => p.Name)
            .ToList();
    }

    public bool TryKillProcess(int pid, bool killTree, out string reason)
    {
        reason = string.Empty;

        Process? process;
        try
        {
            process = Process.GetProcessById(pid);
        }
        catch (Exception ex)
        {
            reason = "No se pudo encontrar el proceso: " + ex.Message;
            return false;
        }

        if (!CanTerminate(process, out reason))
            return false;

        try
        {
            process.Kill(killTree);
            return true;
        }
        catch (Exception ex)
        {
            reason = "No se pudo finalizar el proceso: " + ex.Message;
            return false;
        }
    }

    public bool TrySetPriority(int pid, ProcessPriorityClass priority, out string reason)
    {
        reason = string.Empty;

        try
        {
            var process = Process.GetProcessById(pid);
            if (!CanTerminate(process, out reason))
                return false;

            process.PriorityClass = priority;
            return true;
        }
        catch (Exception ex)
        {
            reason = "No se pudo cambiar prioridad: " + ex.Message;
            return false;
        }
    }

    private bool CanTerminate(Process process, out string reason)
    {
        reason = string.Empty;

        try
        {
            if (process.Id == Environment.ProcessId)
            {
                reason = "No se puede finalizar el proceso del launcher.";
                return false;
            }

            if (ProcessProtection.IsSystemCritical(process.ProcessName))
            {
                reason = "Proceso protegido del sistema o del launcher.";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            reason = "No se pudo validar el proceso: " + ex.Message;
            return false;
        }
    }

    private static bool TryGetResponding(Process process)
    {
        try { return process.Responding; }
        catch { return false; }
    }

    private static string TryGetProcessPath(Process process)
    {
        try { return process.MainModule?.FileName ?? string.Empty; }
        catch { return string.Empty; }
    }

    private static string TryGetStartTime(Process process)
    {
        try { return process.StartTime.ToString("yyyy-MM-dd HH:mm:ss"); }
        catch { return "N/D"; }
    }
}