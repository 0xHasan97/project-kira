using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Kira.Store;

namespace Kira.Guard;

public enum PermissionDecision { Allow, NeedApproval, Deny }

public sealed record ApprovalRequest(string Id, string Capability, string Target, string Summary,
    string CorrelationId, string Fingerprint, DateTimeOffset ExpiresAt);

public sealed record PermissionResult(PermissionDecision Decision, string Reason, string? ApprovalId = null);

/// <summary>Action-bound approval and hash-chained audit, invalidated across process restarts.</summary>
public sealed class Guardian
{
    private readonly Db _db;
    private readonly ConcurrentDictionary<string, Pending> _pending = new();
    private AutonomyMode _mode = AutonomyMode.Autonomous;

    /// <summary>Displays the approval prompt; call <see cref="Resolve"/> with the chosen answer.</summary>
    public Action<ApprovalRequest>? OnApprovalRequired { get; set; }
    public TimeSpan ApprovalTimeout { get; set; } = TimeSpan.FromSeconds(30);

    public Guardian(Db db) => _db = db;

    public AutonomyMode Mode
    {
        get => _mode;
        set { _mode = value; Audit("system", "autonomy", value.ToString(), "Allow", "setting"); }
    }

    private sealed class Pending
    {
        public required ApprovalRequest Request { get; init; }
        public required TaskCompletionSource<bool> Completion { get; init; }
    }

    /// <summary>Validates capability, target, taint, grants, and approval before any tool executes.</summary>
    public async Task<PermissionResult> AuthorizeAsync(string capability, string target, string summary,
        RunContext run, CancellationToken ct = default)
    {
        var deny = DenyGate.Check(capability, target, summary);
        if (deny is not null)
        {
            Audit(run.CorrelationId, capability, target, "Deny", deny);
            return new PermissionResult(PermissionDecision.Deny, deny);
        }

        if (_mode == AutonomyMode.Observer)
        {
            Audit(run.CorrelationId, capability, target, "Deny", "observer mode");
            return new PermissionResult(PermissionDecision.Deny, "Observer mode: read-only.");
        }

        var consequential = DenyGate.IsConsequential(capability) || DenyGate.IsAlwaysConfirm(capability);
        var hasValidGrant = HasValidGrant(capability, target);
        var needsApproval = consequential && !hasValidGrant;

        if (needsApproval)
        {
            var fingerprint = Fingerprint(capability, target, summary);
            var request = new ApprovalRequest(Guid.NewGuid().ToString("N"), capability, target, summary,
                run.CorrelationId, fingerprint, DateTimeOffset.UtcNow.Add(ApprovalTimeout));
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[request.Id] = new Pending { Request = request, Completion = completion };
            Audit(run.CorrelationId, capability, target, "NeedApproval", request.Id);

            var handler = OnApprovalRequired;
            if (handler is null)
            {
                _pending.TryRemove(request.Id, out _);
                Audit(run.CorrelationId, capability, target, "Deny", "no approval handler");
                return new PermissionResult(PermissionDecision.Deny, "No approval interface available.", request.Id);
            }

            bool approved;
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(ApprovalTimeout);
                handler(request);
                var completed = await Task.WhenAny(completion.Task, Task.Delay(Timeout.Infinite, cts.Token));
                approved = completed == completion.Task && await completion.Task;
                if (completed != completion.Task) Resolve(request.Id, false);
            }
            catch (OperationCanceledException) { Resolve(request.Id, false); approved = false; }
            catch (Exception) { Resolve(request.Id, false); approved = false; }

            if (!approved)
            {
                Audit(run.CorrelationId, capability, target, "Deny", "owner declined");
                return new PermissionResult(PermissionDecision.Deny, "Owner declined this action.", request.Id);
            }
        }

        Audit(run.CorrelationId, capability, target, "Allow", run.Foreign ? "tainted-run-approved" : "authorized");
        return new PermissionResult(PermissionDecision.Allow, "Authorized.");
    }

    public bool Resolve(string approvalId, bool yes)
    {
        if (!_pending.TryRemove(approvalId, out var pending)) return false;
        if (DateTimeOffset.UtcNow > pending.Request.ExpiresAt)
        {
            pending.Completion.TrySetResult(false);
            return false;
        }
        pending.Completion.TrySetResult(yes);
        return true;
    }

    public IReadOnlyList<ApprovalRequest> PendingRequests() =>
        _pending.Values.Select(p => p.Request).OrderBy(p => p.ExpiresAt).ToArray();

    public string? VerifyLedger() => _db.VerifyLedger();

    private bool HasValidGrant(string capability, string target)
    {
        foreach (var g in _db.ListGrants())
        {
            if (!g.Capability.Equals(capability, StringComparison.OrdinalIgnoreCase)) continue;
            if (g.ExpiresAt is { } exp && exp <= DateTimeOffset.UtcNow) continue;
            if (g.Mode.Equals("go", StringComparison.OrdinalIgnoreCase)) return true;
            if (g.Mode.Equals("ask", StringComparison.OrdinalIgnoreCase)) continue;
            if (g.Scope == "*" || target.StartsWith(g.Scope, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private void Audit(string corr, string cap, string target, string decision, string result) =>
        _db.AppendAudit(corr, cap, target, decision, result);

    private static string Fingerprint(string cap, string target, string summary)
    {
        var bytes = Encoding.UTF8.GetBytes(string.Join('\u001f', cap, target, summary));
        return Convert.ToHexString(SHA256.HashData(bytes));
    }
}
