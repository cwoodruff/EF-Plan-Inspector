using System.Collections.Concurrent;

namespace EfPlanInspector.Agent.Plans;

/// <summary>
/// Runs plan jobs for one server and database, one at a time, on a background thread.
/// Every command it runs has a timeout (see <see cref="PlanSession.CommandTimeout"/>).
/// </summary>
internal sealed class PlanWorker : IDisposable
{
    private const int MaxQueued = 1000;

    private readonly BlockingCollection<Action> _jobs = new(new ConcurrentQueue<Action>());
    private readonly Thread _thread;
    private int _busy;

    public PlanWorker(string name)
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "EF Plan Inspector plans: " + name };
        _thread.Start();
    }

    public bool IsIdle => _jobs.Count == 0 && Volatile.Read(ref _busy) == 0;

    /// <summary>False when the queue is full or the worker has stopped.</summary>
    public bool TryEnqueue(Action job)
    {
        if (_jobs.IsAddingCompleted || _jobs.Count >= MaxQueued)
            return false;
        try
        {
            _jobs.Add(job);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private void Run()
    {
        foreach (var job in _jobs.GetConsumingEnumerable())
        {
            Interlocked.Exchange(ref _busy, 1);
            try
            {
                job();
            }
            catch
            {
                // Jobs report their own failures; nothing escapes into the app.
            }
            finally
            {
                Interlocked.Exchange(ref _busy, 0);
            }
        }
    }

    public void Dispose() => _jobs.CompleteAdding();
}
