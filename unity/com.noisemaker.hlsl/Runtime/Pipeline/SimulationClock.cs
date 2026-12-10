using System;

namespace Noisemaker.Hlsl
{
    // Fixed-step loop positions from the reference runtime's simulation-clock.js.
    internal sealed class SimulationClock
    {
        private const long MaxSafeInteger = 9007199254740991L;
        private const long MaxStepsPerLoop = (MaxSafeInteger - 2) / 4;
        private const double StepEpsilon = 1e-6;

        internal readonly struct AdvanceResult
        {
            internal readonly long FirstStep, FirstFrame;
            internal readonly int Count;
            internal readonly double DeltaTime;
            internal readonly bool Start;

            internal AdvanceResult(long firstStep, long firstFrame, int count,
                double deltaTime, bool start = false)
            {
                FirstStep = firstStep;
                FirstFrame = firstFrame;
                Count = count;
                DeltaTime = deltaTime;
                Start = start;
            }
        }

        private long _stepsPerLoop = 600;
        private long _loops, _lastStep, _stepsSinceStart;
        private double _lastTime;
        private bool _anchored, _seekPending, _editPending;

        internal double StepSize => 1.0 / _stepsPerLoop;

        internal void SetLoopDuration(double seconds)
        {
            if (_anchored) _seekPending = true;
            double steps = double.IsFinite(seconds) && seconds > 0 ? seconds * 60 : 0;
            double whole = Math.Floor(steps);
            if (steps - whole >= 0.5) whole++;
            _stepsPerLoop = (long)Math.Max(1, Math.Min(MaxStepsPerLoop, whole));
        }

        internal void Reset()
        {
            _anchored = _seekPending = _editPending = false;
            _loops = _lastStep = _stepsSinceStart = 0;
            _lastTime = 0;
        }

        internal void Seek(double time)
        {
            if (!_anchored || !TryGridStep(time, out long step)) return;
            _seekPending = false;
            _loops = 0;
            _lastTime = time;
            _lastStep = step;
        }

        internal void MarkEdit() { _editPending = true; }
        internal void ClearEdit() { _editPending = false; }

        internal double StepTime(long step)
        {
            return (double)((step % _stepsPerLoop + _stepsPerLoop) % _stepsPerLoop) / _stepsPerLoop;
        }

        internal AdvanceResult Advance(double time, bool stopped)
        {
            if (!TryGridStep(time, out long step)) return default;
            bool edit = _editPending;
            _editPending = false;

            if (!_anchored) return Anchor(time, step, true);
            if (_seekPending)
            {
                Seek(time);
                return default;
            }

            bool sameTime = time <= _lastTime && _lastTime - time <= StepEpsilon / _stepsPerLoop;
            long loops = !sameTime && time < _lastTime ? _loops + 1 : _loops;
            if (sameTime) TryGridStep(_lastTime, out step);
            long jumpLimit = Math.Min(30, (_stepsPerLoop + 1) / 2);
            double deltaTime = sameTime ? 0 : loops - _loops + (time - _lastTime);
            // Bound the loop count before multiplying to keep the grid index safe.
            if (loops > (2 * MaxSafeInteger) / _stepsPerLoop)
                return Anchor(time, step, false);
            long target = loops * _stepsPerLoop + step;
            long due = target - _lastStep;
            if (target < -MaxSafeInteger || target >= MaxSafeInteger ||
                due < 0 || due > jumpLimit || deltaTime < 0)
                return Anchor(time, step, false);

            if (!sameTime)
            {
                _loops = loops;
                _lastTime = time;
            }
            long firstStep = _lastStep + 1;
            int count = (int)due;
            if (count > 0)
                _lastStep = target;
            else if (edit && stopped)
                count = 1;
            var result = new AdvanceResult(firstStep, _stepsSinceStart, count, deltaTime);
            _stepsSinceStart += count;
            return result;
        }

        private bool TryGridStep(double time, out long step)
        {
            double grid = Math.Floor(time * _stepsPerLoop + StepEpsilon);
            if (!double.IsFinite(grid) || grid <= -MaxSafeInteger || grid >= MaxSafeInteger)
            {
                step = 0;
                return false;
            }
            step = (long)grid;
            return true;
        }

        private AdvanceResult Anchor(double time, long step, bool start)
        {
            _anchored = true;
            _seekPending = false;
            _loops = 0;
            _lastTime = time;
            _lastStep = step;
            _stepsSinceStart = 1;
            return new AdvanceResult(step, 0, 1, 0, start);
        }
    }
}
