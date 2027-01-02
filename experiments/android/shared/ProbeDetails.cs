namespace Wickwharf;

internal sealed class ProbeDetails
{
    public string? DeviceError { get; set; }
    public string? AudioError { get; set; }
    readonly List<string> images = [];
    bool failed;

    public void Image(string game, double mean, double fraction, bool pass)
    {
        string label = game == "relay" ? "RELAY" : "Wickwharf";
        images.Add(FormattableString.Invariant(
            $"{label} {(pass ? "통과" : "실패")} · 평균 오차 {mean:F3} · 큰 오차 {fraction*100:F2}%"));
        failed |= !pass;
    }

    public string Failures => (DeviceError == null ? "" : "\nGPU · " + DeviceError) +
        (failed ? "\n" + string.Join("\n", images) : "") +
        (AudioError == null ? "" : "\n소리 · " + AudioError);
}
