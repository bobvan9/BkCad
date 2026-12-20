using System;
using System.Collections.Generic;
using System.Text;
using BkCad.TunnelHost;
using WixToolset.Dtf.WindowsInstaller;

namespace BkCad.SetupCa;

public static class SetupActions
{
    private const int MaxListedConflicts = 5;

    // Scans for external WireGuard tunnel services that installing BkCad's tunnel engine will
    // stop and remove, and publishes the result for the BkWireGuardDlg confirmation page:
    // WGCONFLICTS holds a human-readable list, WGCONFLICTSFOUND is "1" when it is non-empty.
    [CustomAction]
    public static ActionResult ScanWireGuardConflicts(Session session)
    {
        try
        {
            using var scm = WindowsScm.ReadOnly();
            var cleaner = TunnelConflictCleaner.Create(scm, TunnelPaths.Default(), line => session.Log(line));
            IReadOnlyList<TunnelConflict> conflicts = cleaner.FindConflicts();
            string summary = Describe(conflicts);
            if (summary.Length == 0)
            {
                session.Log("conflict check: no conflicting external WireGuard tunnel services detected.");
            }
            else
            {
                foreach (TunnelConflict conflict in conflicts)
                    session.Log($"conflict check: detected {conflict.ServiceName} ({conflict.Reason}{DetailSuffix(conflict)})");
            }
            session["WGCONFLICTS"] = summary;
            session["WGCONFLICTSFOUND"] = summary.Length > 0 ? "1" : "";
        }
        catch (Exception ex)
        {
            session.Log("conflict check: scan failed, the engine will still check during installation: " + ex.Message);
            session["WGCONFLICTS"] = "";
            session["WGCONFLICTSFOUND"] = "";
        }
        return ActionResult.Success;
    }

    internal static string Describe(IReadOnlyList<TunnelConflict> conflicts)
    {
        if (conflicts.Count == 0)
            return "";
        var sb = new StringBuilder();
        int listed = Math.Min(conflicts.Count, MaxListedConflicts);
        for (int i = 0; i < listed; i++)
        {
            if (i > 0)
                sb.Append("；");
            sb.Append(DescribeOne(conflicts[i]));
        }
        if (conflicts.Count > listed)
            sb.Append($"；…以及另外 {conflicts.Count - listed} 个隧道");
        return sb.ToString();
    }

    private static string DescribeOne(TunnelConflict conflict)
    {
        if (conflict.Reason == TunnelConflictReason.SameName)
            return $"{conflict.ServiceName}（与本机 BkCad 隧道同名）";
        string detail = conflict.Detail.Length > 0 ? conflict.Detail : "与 BkCad";
        return $"{conflict.ServiceName}（IP 网段 {detail} 与 BkCad 隧道网段重叠）";
    }

    private static string DetailSuffix(TunnelConflict conflict) =>
        conflict.Detail.Length > 0 ? ", " + conflict.Detail : "";
}
