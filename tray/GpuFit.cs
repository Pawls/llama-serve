// Whether a loaded model really fits on its card. When another program holds VRAM, Windows does not refuse the engine:
// it moves some of the engine's memory out of the card, and the model runs several times slower without a word. The
// moved part is what a process has committed on the GPU less what is on the card (local) and in shared memory it
// asked for (non local): 0 for a model that fits. Free VRAM says nothing. Measured: README.md § Changing a model's settings.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;

static class GpuFit
{
    // A model that fits reads 0; small buffers may move without a cost anyone notices.
    public const int LimitMiB = 256;

    static readonly Regex ProcessId = new Regex(@"^pid_(\d+)_");

    // MiB of the processes' GPU memory that Windows moved off the cards; null when the counters cannot be read.
    public static int? DisplacedMiB(ICollection<int> processIds)
    {
        if (processIds.Count == 0) return null;
        try
        {
            InstanceDataCollectionCollection counters = new PerformanceCounterCategory("GPU Process Memory").ReadCategory();
            Func<string, Dictionary<string, long>> read = name => counters[name].Values.Cast<InstanceData>()
                .ToDictionary(instance => instance.InstanceName, instance => instance.RawValue);
            return DisplacedMiB(processIds, read("Total Committed"), read("Local Usage"), read("Non Local Usage"));
        }
        catch (Exception) { return null; }   // no such counters, or an instance ended while they were read
    }

    // The three are bytes by counter instance, "pid_<id>_luid_<card>_phys_0": one per process and card.
    public static int? DisplacedMiB(ICollection<int> processIds, IDictionary<string, long> committed, IDictionary<string, long> local, IDictionary<string, long> nonLocal)
    {
        long displaced = 0;
        bool found = false;
        foreach (KeyValuePair<string, long> instance in committed)
        {
            Match pid = ProcessId.Match(instance.Key);
            if (!pid.Success || !processIds.Contains(int.Parse(pid.Groups[1].Value))) continue;
            long onCard, shared;
            if (!local.TryGetValue(instance.Key, out onCard) || !nonLocal.TryGetValue(instance.Key, out shared)) continue;
            found = true;
            displaced += Math.Max(0, instance.Value - onCard - shared);
        }
        return found ? (int?)(displaced / (1024 * 1024)) : null;
    }

    public static bool Fits(int? displacedMiB) { return !displacedMiB.HasValue || displacedMiB.Value <= LimitMiB; }

    public static string Message(string model, int displacedMiB)
    {
        return model + " does not fit: Windows moved " + (displacedMiB / 1024.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
            + " GB of it out of GPU memory, where it runs several times slower.";
    }
}
