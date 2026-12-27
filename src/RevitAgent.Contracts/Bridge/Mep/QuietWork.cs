namespace RevitAgent.Contracts.Bridge.Mep
{
    using System;
    using System.Diagnostics;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>Thrown on Revit's thread by a read that came to a value which Revit is still calculating. It runs again from its start afterwards.</summary>
    internal sealed class NotQuietException : Exception
    {
        public NotQuietException()
            : base("Revit is still calculating.")
        {
        }
    }

    /// <summary>
    /// One Bridge call scheduled onto Revit's thread, that waits there for the end of Revit's own calculation of pipe and duct networks. After a change
    /// Revit calculates in the background while its main thread is idle (22 s for 834 deleted fittings); an edit that starts meanwhile, or a read of a
    /// flow, can hang it for good (seen live on 2026-12-27). Only Revit's thread can ask whether it calculates, so the call asks, gives the thread back
    /// and comes again a moment later. Until it really begins it counts as not started and can be cancelled.
    /// </summary>
    /// <typeparam name="TApp">UIApplication; another type in tests.</typeparam>
    internal sealed class QuietWork<TApp> : IBridgeWork
    {
        /// <summary>A shorter wait is not told in the answer.</summary>
        private const double WorthTelling = 3;

        private const int Pending = 0;
        private const int Running = 1;
        private const int Done = 2;
        private const int Cancelled = 3;

        private static readonly TimeSpan AskAgain = TimeSpan.FromMilliseconds(400);

        private readonly TaskCompletionSource<object?> _tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly string _tool;
        private readonly QuietNeed _need;
        private readonly double _most;
        private readonly Func<TApp, bool, object?> _work;
        private readonly Func<TApp, bool> _calculates;
        private readonly Action<QuietWork<TApp>> _enqueue;
        private readonly IBridgeLog _log;
        private readonly Func<double> _now;
        private readonly Func<CancellationToken, Task> _pause;
        private int _state;
        private int _givenUp;

        // Only used on Revit's thread.
        private bool _asks;
        private bool _mayWait = true;
        private double _waited;
        private double? _since;

        /// <param name="tool">Its rule (<see cref="QuietRules"/>) says when to wait and what becomes of it without an end.</param>
        /// <param name="most">Seconds that the call may wait in all.</param>
        /// <param name="work">Runs on Revit's thread; told whether it may still end with <see cref="NotQuietException"/>. Without that it has to do what it can.</param>
        /// <param name="calculates">Whether Revit is calculating the document of the call. Asked on Revit's thread.</param>
        /// <param name="enqueue">Hands the call to Revit's thread, which calls <see cref="Run"/>.</param>
        /// <param name="now">For tests: seconds from any start on.</param>
        /// <param name="pause">For tests: the time until the next question.</param>
        public QuietWork(
            string tool,
            double most,
            Func<TApp, bool, object?> work,
            Func<TApp, bool> calculates,
            Action<QuietWork<TApp>> enqueue,
            IBridgeLog log,
            Func<double>? now = null,
            Func<CancellationToken, Task>? pause = null)
        {
            (_tool, _need, _most) = (tool, QuietRules.Of(tool), most);
            (_work, _calculates, _enqueue, _log) = (work, calculates, enqueue, log);
            var watch = Stopwatch.StartNew();
            _now = now ?? (() => watch.Elapsed.TotalSeconds);
            _pause = pause ?? (token => Task.Delay(AskAgain, token));
            _asks = _need is QuietNeed.Must or QuietNeed.Before;
        }

        public Task<object?> Completion => _tcs.Task;

        public bool Started => Volatile.Read(ref _state) is Running or Done;

        public bool TryCancelIfNotStarted()
        {
            // A read that is running just now, and then finds out that it has to wait, must not come again after its caller was answered.
            Interlocked.Exchange(ref _givenUp, 1);
            if (Interlocked.CompareExchange(ref _state, Cancelled, Pending) != Pending)
            {
                return false;
            }

            _stop.Cancel();
            _tcs.TrySetCanceled();
            return true;
        }

        /// <summary>Runs on Revit's thread (inside ExternalEvent.Execute).</summary>
        public void Run(TApp app)
        {
            var previous = SynchronizationContext.Current;
            try
            {
                // No UI SynchronizationContext while tools run: protects against sync-over-async deadlocks.
                SynchronizationContext.SetSynchronizationContext(null);
                if (Volatile.Read(ref _state) == Pending && (!_asks || MayBegin(app)) && Interlocked.CompareExchange(ref _state, Running, Pending) == Pending)
                {
                    Work(app);
                }
            }
            catch (Exception ex)
            {
                Volatile.Write(ref _state, Done);
                _tcs.TrySetException(ex);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        }

        private void Work(TApp app)
        {
            try
            {
                var result = _work(app, _mayWait);
                if (_waited > WorthTelling && result is WireObject answer)
                {
                    answer["waited"] = Waited();
                }

                // Serialize here, on the Revit thread: results may hold lazy sequences over Revit objects
                // that must not be enumerated from the pipe thread.
                var json = new WireRawJson(WireJson.Serialize(result));
                Volatile.Write(ref _state, Done);
                _tcs.TrySetResult(json);
            }
            catch (NotQuietException) when (_mayWait)
            {
                _asks = true;
                Interlocked.Exchange(ref _state, Pending);
                if (Volatile.Read(ref _givenUp) != 0)
                {
                    TryCancelIfNotStarted();
                }
                else
                {
                    ComeAgain();
                }
            }
            catch (BridgeToolException ex) when (ex.Code == GatewayErrorCodes.Busy && _waited > WorthTelling)
            {
                throw new BridgeToolException(ex.Code, ex.Message + " (" + Waited() + ")", ex.Details);
            }
        }

        /// <summary>Whether the call may begin now. When not, it comes again or has got its answer.</summary>
        private bool MayBegin(TApp app)
        {
            var (calculates, now) = (_calculates(app), _now());
            var waited = _waited + (now - (_since ?? now));
            if (calculates && waited < _most)
            {
                ComeAgain();
                return false;
            }

            if (_since != null)
            {
                _log.Info(_tool + " waited " + waited.ToString("0.0", CultureInfo.InvariantCulture) + " s for Revit's network calculation: "
                    + (!calculates ? "it has ended" : _need == QuietNeed.Must ? "it goes on, so the call did not start" : "it goes on, and so does the call"));
            }

            (_waited, _since) = (waited, null);
            _mayWait = !calculates && waited < _most;
            _asks = false;
            if (!calculates || _need != QuietNeed.Must)
            {
                return true;
            }

            if (Interlocked.CompareExchange(ref _state, Done, Pending) == Pending)
            {
                _tcs.TrySetException(new BridgeToolException(
                    GatewayErrorCodes.Busy,
                    "Revit is still calculating pipe and duct networks after the last change (" + Waited() + "). '" + _tool
                    + "' did NOT start, because a change that starts now can hang Revit for good. Try again in a minute.",
                    new WireObject { { "started", false }, { "waited_sec", Math.Round(_waited, 1) } }));
            }

            return false;
        }

        /// <summary>Gives Revit its thread back for a moment.</summary>
        private void ComeAgain()
        {
            _since ??= _now();
            _ = Task.Run(async () =>
            {
                try
                {
                    await _pause(_stop.Token).ConfigureAwait(false);
                    _enqueue(this);
                }
                catch (OperationCanceledException)
                {
                    // nobody waits for the call any more
                }
                catch (Exception ex)
                {
                    if (Interlocked.CompareExchange(ref _state, Done, Pending) == Pending)
                    {
                        _tcs.TrySetException(ex);
                    }
                }
            });
        }

        private string Waited() => "waited " + _waited.ToString("0", CultureInfo.InvariantCulture) + " s for Revit's network calculation";
    }
}
