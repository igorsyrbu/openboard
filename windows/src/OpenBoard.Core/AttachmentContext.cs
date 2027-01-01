namespace OpenBoard.Core;

/// <summary>
/// The target an asynchronous paste or pick belongs to: a task selection or a draft sheet. Capturing
/// it before the first await and invalidating it when the target changes cancels the operation's token
/// so a late clipboard read or file copy cannot land on another task.
/// </summary>
public sealed class AttachmentContext
{
    private readonly object gate = new();
    private long version;
    private CancellationTokenSource cancellation = new();

    public (long Version, CancellationToken Token) Capture()
    {
        lock (gate) return (version, cancellation.Token);
    }

    public bool IsCurrent(long version)
    {
        lock (gate) return version == this.version;
    }

    public void Invalidate()
    {
        CancellationTokenSource previous;
        lock (gate)
        {
            version++;
            previous = cancellation;
            cancellation = new CancellationTokenSource();
        }
        previous.Cancel();
    }
}
