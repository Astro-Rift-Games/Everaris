#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Fusion;
using Unity.Profiling;
using UnityEngine;

namespace Tests.PlayMode.Performance
{
    /// <summary>Samples Unity counters once per frame and turns one window of samples into a report.</summary>
    internal sealed class PerformanceWindowRecorder : IDisposable
    {
        private readonly struct Source
        {
            public readonly string Name;
            public readonly string Unit;
            public readonly Func<double> Read;

            public Source(string name, string unit, Func<double> read)
            {
                Name = name;
                Unit = unit;
                Read = read;
            }
        }

        private readonly List<Source> _sources = new();
        private readonly List<ProfilerRecorder> _recorders = new();
        private readonly Dictionary<string, (string Unit, List<double> Samples)> _samples = new();

        /// <param name="includeFrameCounters">False when the process runs two peers: its frame counters belong to neither.</param>
        public PerformanceWindowRecorder(bool includeFrameCounters)
        {
            if (!includeFrameCounters) return;
            AddCounter("frame_main_thread_ms", "ms", ProfilerCategory.Internal, "Main Thread", 1e-6);
            AddCounter("gc_alloc_frame_bytes", "B", ProfilerCategory.Memory, "GC Allocated In Frame");
            AddCounter("gc_alloc_frame_count", "count", ProfilerCategory.Memory, "GC Allocation In Frame Count");
            AddCallCount("instantiate_frame_count", ProfilerCategory.Loading, "Instantiate");
            AddCallCount("destroy_frame_count", new ProfilerCategory("Other"), "Destroy");
            AddSource("frame_time_ms", "ms", () => Time.unscaledDeltaTime * 1000.0);
            AddCounter("draw_calls", "count", ProfilerCategory.Render, "Draw Calls Count");
            AddCounter("setpass_calls", "count", ProfilerCategory.Render, "SetPass Calls Count");
            AddCounter("render_thread_ms", "ms", ProfilerCategory.Render, "CPU Render Thread Frame Time", 1e-6);
            // "Used Textures" stays at zero with the 2D renderer; the loaded textures are what atlases change.
            AddCounter("texture_memory_bytes", "B", ProfilerCategory.Memory, "Texture Memory");
            AddCounter("texture_count", "count", ProfilerCategory.Memory, "Texture Count");
        }

        public void AddSource(string name, string unit, Func<double> read) => _sources.Add(new Source(name, unit, read));

        /// <summary>Adds one sample of a quantity that is not read once per frame.</summary>
        public void Add(string name, string unit, double value)
        {
            if (!_samples.TryGetValue(name, out var entry)) _samples[name] = entry = (unit, new List<double>(2048));
            entry.Samples.Add(value);
        }

        public double Total(string name)
        {
            double total = 0;
            foreach (double sample in _samples[name].Samples) total += sample;
            return total;
        }

        public void SampleFrame()
        {
            foreach (Source source in _sources) Add(source.Name, source.Unit, source.Read());
        }

        public void Clear()
        {
            foreach (var entry in _samples.Values) entry.Samples.Clear();
        }

        public PerformanceReport ToReport(string scenario)
        {
            PerformanceReport report = PerformanceReportStore.CreateReport(scenario);
            foreach (KeyValuePair<string, (string Unit, List<double> Samples)> entry in _samples)
                report.Metrics.Add(PerformanceMetric.FromSamples(entry.Key, entry.Value.Unit, entry.Value.Samples));
            return report;
        }

        public void Dispose()
        {
            foreach (ProfilerRecorder recorder in _recorders) recorder.Dispose();
            _recorders.Clear();
        }

        private void AddCounter(string name, string unit, ProfilerCategory category, string counter, double scale = 1)
        {
            ProfilerRecorder recorder = Start(category, counter, ProfilerRecorderOptions.Default);
            AddSource(name, unit, () => recorder.LastValue * scale);
        }

        private void AddCallCount(string name, ProfilerCategory category, string marker)
        {
            ProfilerRecorder recorder = Start(category, marker,
                ProfilerRecorderOptions.Default | ProfilerRecorderOptions.SumAllSamplesInFrame);
            AddSource(name, "count", () => recorder.Count == 0 ? 0 : recorder.GetSample(recorder.Count - 1).Count);
        }

        private ProfilerRecorder Start(ProfilerCategory category, string counter, ProfilerRecorderOptions options)
        {
            ProfilerRecorder recorder = ProfilerRecorder.StartNew(category, counter, 1, options);
            if (!recorder.Valid) throw new InvalidOperationException($"Profiler counter '{counter}' is not available.");
            _recorders.Add(recorder);
            return recorder;
        }
    }

    /// <summary>
    /// Runs the scripted load on forward ticks and measures each forward tick of its runner: wall time and managed bytes.
    /// The load itself runs before the measured bracket opens, so only what the game does with it is measured.
    /// </summary>
    internal sealed class PerformanceTickProbe : SimulationBehaviour, IBeforeTick, IAfterTick
    {
        private readonly Stopwatch _stopwatch = new();
        private ProfilerRecorder _allocated;
        private long _allocatedBefore;
        private bool _measuring;

        private Action<int> _load;

        public Action<double, long> TickMeasured;
        public Exception LoadException { get; private set; }
        public int ForwardTicks { get; private set; }
        public long AllocatedBytes => _allocated.CurrentValue;

        /// <summary>Starts the script at tick zero: the fixture set up takes a different number of ticks on every run.</summary>
        public void StartLoad(Action<int> load)
        {
            ForwardTicks = 0;
            _load = load;
        }

        public void StopLoad() => _load = null;

        private void OnEnable() => _allocated = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");

        private void OnDisable() => _allocated.Dispose();

        void IBeforeTick.BeforeTick()
        {
            if (!Runner.IsForward) return;
            try
            {
                _load?.Invoke(ForwardTicks);
            }
            catch (Exception exception)
            {
                LoadException ??= exception;
                _load = null;
            }

            ForwardTicks++;
            _measuring = true;
            _allocatedBefore = _allocated.CurrentValue;
            _stopwatch.Restart();
        }

        void IAfterTick.AfterTick()
        {
            if (!_measuring) return;
            _measuring = false;
            _stopwatch.Stop();
            TickMeasured?.Invoke(_stopwatch.Elapsed.TotalMilliseconds, _allocated.CurrentValue - _allocatedBefore);
        }
    }
}
#endif
