using System;
using System.Threading;

namespace SharafDownloader
{
    /// <summary>
    /// Thread-safe global token-bucket bandwidth limiter shared across all active downloads.
    /// Set LimitBytesPerSecond to 0 for unlimited throughput.
    /// </summary>
    public class SpeedLimiter
    {
        private readonly object _lock = new object();
        private long _limitBytesPerSecond;
        private double _availableTokens;
        private DateTime _lastRefillUtc = DateTime.UtcNow;

        public long LimitBytesPerSecond
        {
            get { return Interlocked.Read(ref _limitBytesPerSecond); }
            set
            {
                long safe = value < 0 ? 0 : value;
                lock (_lock)
                {
                    _limitBytesPerSecond = safe;
                    _availableTokens = safe > 0 ? Math.Min(safe, Math.Max(16384, safe * 0.25)) : 0;
                    _lastRefillUtc = DateTime.UtcNow;
                }
            }
        }

        public void SetLimitKBps(int kbps)
        {
            LimitBytesPerSecond = kbps <= 0 ? 0 : ((long)kbps * 1024L);
        }

        public void Consume(int byteCount, CancellationToken ct)
        {
            if (byteCount <= 0) return;
            int remaining = byteCount;

            while (remaining > 0)
            {
                ct.ThrowIfCancellationRequested();
                int waitMs = 0;

                lock (_lock)
                {
                    long limit = _limitBytesPerSecond;
                    if (limit <= 0) return;

                    DateTime now = DateTime.UtcNow;
                    double elapsed = (now - _lastRefillUtc).TotalSeconds;
                    if (elapsed > 0)
                    {
                        double burstCap = Math.Max(16384.0, limit * 0.5);
                        _availableTokens = Math.Min(burstCap, _availableTokens + elapsed * limit);
                        _lastRefillUtc = now;
                    }

                    if (_availableTokens >= 1.0)
                    {
                        int take = (int)Math.Min(remaining, Math.Floor(_availableTokens));
                        if (take > 0)
                        {
                            _availableTokens -= take;
                            remaining -= take;
                            if (remaining <= 0) return;
                        }
                    }

                    double deficit = Math.Min(remaining, Math.Max(1024.0, limit * 0.05)) - _availableTokens;
                    if (deficit > 0)
                    {
                        waitMs = (int)Math.Ceiling((deficit / limit) * 1000.0);
                        if (waitMs < 5) waitMs = 5;
                        if (waitMs > 200) waitMs = 200;
                    }
                    else
                    {
                        waitMs = 5;
                    }
                }

                if (ct.WaitHandle.WaitOne(waitMs))
                {
                    throw new OperationCanceledException(ct);
                }
            }
        }
    }
}
