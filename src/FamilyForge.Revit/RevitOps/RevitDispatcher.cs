using System;
using System.Collections.Concurrent;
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

        public Task<T> InvokeAsync<T>(Func<UIApplication, T> work)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            _queue.Enqueue(app =>
            {
                try { tcs.SetResult(work(app)); }
                catch (Exception e) { tcs.SetException(e); }
            });
            var r = _event.Raise();
            if (r != ExternalEventRequest.Accepted && r != ExternalEventRequest.Pending)
                tcs.TrySetException(new InvalidOperationException($"Revit did not accept the request ({r}). Finish the active command or close open dialogs, then retry."));
            return tcs.Task;
        }

        public Task InvokeAsync(Action<UIApplication> work) => InvokeAsync<bool>(app => { work(app); return true; });

        public void Execute(UIApplication app)
        {
            while (_queue.TryDequeue(out var job)) job(app);
        }

        public string GetName() => "FamilyForge";
    }
}
