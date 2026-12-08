using System;
using System.Collections.Generic;

namespace ProbablyStolenTools
{
    internal enum CallbackCancellation { None, ShopDialogue, PhoneDialogue }

    // Expiry releases only a bookkeeping record and does not prove the
    // coroutine stopped. The action still checks the scene and timeline.
    internal sealed class CheckpointCallbackTracker
    {
        private const double GraceSeconds = 2;
        private readonly Dictionary<long, (double Deadline, CallbackCancellation Cancellation, string Source)> _pending = new();
        private readonly List<long> _remove = new();
        private long _nextToken;
        internal int Count => _pending.Count;

        internal long Add(double now, float delay, CallbackCancellation cancellation, string source)
        {
            double deadline = float.IsNaN(delay) || float.IsInfinity(delay)
                ? double.PositiveInfinity : now + Math.Max(0, delay) + GraceSeconds;
            long token = ++_nextToken;
            _pending.Add(token, (deadline, cancellation, source));
            return token;
        }

        internal void Complete(long token) => _pending.Remove(token);
        internal void Clear() => _pending.Clear();

        internal int Cancel(CallbackCancellation cancellation)
        {
            if (cancellation == CallbackCancellation.None) return 0;
            foreach (var pair in _pending)
                if (pair.Value.Cancellation == cancellation) _remove.Add(pair.Key);
            int count = _remove.Count;
            RemoveMarked();
            return count;
        }

        internal string RemoveOverdue(double now)
        {
            string sources = "";
            foreach (var pair in _pending)
            {
                if (!(now >= pair.Value.Deadline) || double.IsInfinity(pair.Value.Deadline)) continue;
                if (_remove.Count < 4) sources += (_remove.Count == 0 ? "" : ", ") + pair.Value.Source;
                _remove.Add(pair.Key);
            }
            if (_remove.Count == 0) return null;
            string result = _remove.Count + " [" + sources + (_remove.Count > 4 ? ", …" : "") + "]";
            RemoveMarked();
            return result;
        }

        internal string Describe()
        {
            int n = 0;
            string result = "";
            foreach (var entry in _pending.Values)
            {
                if (n == 4) return result + ", …";
                result += (n++ == 0 ? "" : ", ") + entry.Source;
            }
            return result;
        }

        private void RemoveMarked()
        {
            foreach (long token in _remove) _pending.Remove(token);
            _remove.Clear();
        }
    }
}
