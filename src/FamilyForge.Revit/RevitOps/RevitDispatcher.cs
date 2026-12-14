using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.UI;

namespace FamilyForge.Revit.RevitOps
{
    /// <summary>
    /// Queues work for Revit's API thread through one ExternalEvent and hands back a Task.
    /// AI calls never run in here; only short Revit operations do.
    /// </summary>
    public sealed class RevitDispatcher : IExternalEventHandler
    {
        private readonly ConcurrentQueue<Action<UIApplication>> _queue = new ConcurrentQueue<Action<UIApplication>>();
        private ExternalEvent _event;

        /// <summary>Must be called in a valid Revit API context (OnStartup or a command).</summary>
        public void Initialize() { if (_event == null) _event = ExternalEvent.Create(this); }

        public async Task<T> InvokeAsync<T>(Func<UIApplication, T> work, CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            if (_event == null) throw new InvalidOperationException("Revit's FamilyForge dispatcher is unavailable.");

            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            int claimed = 0;

            void Reject(Exception error)
            {
                if (Interlocked.CompareExchange(ref claimed, 1, 0) != 0) return;
                if (error is OperationCanceledException) completion.TrySetCanceled();
                else completion.TrySetException(error);
            }

            using (var deadline = new Timer(_ => Reject(new TimeoutException(
                "Revit did not start the request within 30 seconds. Finish any active command or close open Revit dialogs, then retry.")),
                null, TimeSpan.FromSeconds(30), Timeout.InfiniteTimeSpan))
            using (cancellation.Register(() => Reject(new OperationCanceledException())))
            {
                _queue.Enqueue(app =>
                {
                    // A request that failed, timed out, or was cancelled while queued must never run later.
                    if (Interlocked.CompareExchange(ref claimed, 1, 0) != 0) return;
                    try { completion.TrySetResult(work(app)); }
                    catch (OperationCanceledException) { completion.TrySetCanceled(); }
                    catch (Exception e) { completion.TrySetException(e); }
                });
                try
                {
                    var result = _event.Raise();
                    if (result != ExternalEventRequest.Accepted && result != ExternalEventRequest.Pending)
                        Reject(new InvalidOperationException($"Revit did not accept the request ({result}). Finish the active command or close open dialogs, then retry."));
                }
                catch (Exception e) { Reject(e); }
                return await completion.Task.ConfigureAwait(false);
            }
        }

        public Task InvokeAsync(Action<UIApplication> work) => InvokeAsync<bool>(app => { work(app); return true; });

        public void Execute(UIApplication app)
        {
            while (_queue.TryDequeue(out var job)) job(app);
        }

        public string GetName() => "FamilyForge";
    }
}
