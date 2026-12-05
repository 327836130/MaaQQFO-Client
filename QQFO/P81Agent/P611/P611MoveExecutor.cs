using System.Diagnostics;

namespace QQFO.P81;

// Adapter for the existing MoveAction / IMoveExecutor contract.
// The caller owns the execution session and supplies its execution method.
// No registration, process discovery, or session ownership is performed here.
internal sealed class P611MoveExecutor(
    long? controllerWindow,
    Func<MoveRequest, Func<bool>, global::P611MoveResult> execute) : IMoveExecutor
{
    private const string ExecutorId = "p611";

    public MoveResult Execute(MoveRequest request, Func<bool> stopping)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            if (controllerWindow is null or 0)
                return Empty("controller_window_mismatch", MoveOutcome.Rejected);
            if (stopping())
                return Empty("move_cancelled", MoveOutcome.Cancelled);

            return ConvertResult(request, controllerWindow, execute(request, stopping));
        }
        catch (OperationCanceledException)
        {
            return Empty("move_cancelled", MoveOutcome.Cancelled);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"P611 adapter {request.Id}: {error.GetType().Name}: {error.Message}");
            return Empty("move_failed", MoveOutcome.Failed);
        }

        MoveResult Empty(string status, MoveOutcome outcome) => new(status, outcome,
            new(request.Id, null, controllerWindow, null, null, null, false, false,
                Stopwatch.GetElapsedTime(started).TotalMilliseconds, ExecutorId,
                MovePhase.Validated.ToString(), outcome.ToString()));
    }

    internal static MoveResult ConvertResult(MoveRequest request, long? hwnd, global::P611MoveResult result)
    {
        var (status, outcome) = result.Status switch
        {
            global::P611MoveStatus.Arrived => ("move_arrived", MoveOutcome.Completed),
            global::P611MoveStatus.AlreadyAtTarget => ("move_already_at_target", MoveOutcome.Completed),
            global::P611MoveStatus.NativeReturned => ("move_arrival_unconfirmed", MoveOutcome.Failed),
            global::P611MoveStatus.Cancelled => ("move_cancelled", MoveOutcome.Cancelled),
            global::P611MoveStatus.Timeout => ("move_timeout", MoveOutcome.TimedOut),
            global::P611MoveStatus.Busy => ("move_busy", MoveOutcome.Rejected),
            global::P611MoveStatus.NotReady => ("move_not_ready", MoveOutcome.Rejected),
            global::P611MoveStatus.InvalidArgument => ("invalid_parameter", MoveOutcome.Rejected),
            _ => ("move_failed", MoveOutcome.Failed)
        };

        var phase = MovePhase.Validated;
        if (result.RequestMayHaveBeenPosted)
        {
            phase = result.LastState switch
            {
                global::P611State.Pending => MovePhase.Pending,
                global::P611State.Running => MovePhase.Executing,
                _ => MovePhase.Submitted
            };
        }
        if (result.NativeReturned) phase = MovePhase.Returned;

        MovePoint? start = Point(result.StartX, result.StartY);
        MovePoint? target = Point(result.TargetX, result.TargetY);

        // MoveSnapshot also requires independently observed movement state and
        // absolute counters. P611MoveResult does not contain those fields.
        // Do not synthesize a snapshot, intermediate observation, or stop ack.
        var receipt = new MoveReceipt(request.Id,
            result.ProcessId > 0 ? result.ProcessId : null,
            hwnd, start, target, null, false, false,
            result.ElapsedMs, ExecutorId, phase.ToString(), outcome.ToString());
        return new(status, outcome, receipt);
    }

    private static MovePoint? Point(int? x, int? y) =>
        x.HasValue && y.HasValue ? new(x.Value, y.Value) : null;
}
