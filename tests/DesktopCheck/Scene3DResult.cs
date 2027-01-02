namespace DesktopCheck;

internal sealed record SceneLoad(int Objects, int Triangles, int Models, int Materials, int FiveMaps,
    int Masked, int Mirrored, int Moving, int Casters, int TextureSize)
{
    public bool Pass => Objects == 500 && Triangles >= 500_000 && Models >= 10 && Materials >= 8 &&
        FiveMaps * 2 >= Materials && Masked == 50 && Mirrored == 50 && Moving == 250 &&
        Casters == Objects + 1 && TextureSize == 1024;
}

internal sealed record CpuChecks(int Bodies, Stats ShortRayUs, Stats DiagonalRayUs, Stats TickUs, bool Won, double ElapsedMs);

internal sealed class Scene3DResult
{
    public ScenePixels? Swatches { get; set; }
    public ScenePixels? Shadow { get; set; }
    public SceneLoad? Load { get; set; }
    public CpuChecks? Cpu { get; set; }
    public string? CpuReason => Cpu == null ? "CPU checks incomplete or out of time" : null;
    public double? ModelReadMs { get; set; }
    public double? UploadMs { get; set; }
    public double? FirstDrawMs { get; set; }
    public int VerifiedLoads { get; set; }
    public List<double> ShadowCostMs { get; } = [];
    public double ElapsedMs { get; set; }
    public bool? Pass { get; private set; }
    public string Reason { get; private set; } = "측정 중";

    // Five seconds are reserved for draining the last submission, disposal and writing the file.
    public static bool Expired(long elapsedMs) => elapsedMs >= 85_000;

    public void Grade(List<Trial> runs, bool reference, bool software, bool timedOut)
    {
        ShadowCostMs.Clear();
        bool complete = runs.Count == 8;
        bool drawsMatch = true;
        foreach (var run in runs) run.GradeScene3D(reference && !software && !timedOut);
        for (int round = 1; round <= 2; round++)
        {
            Trial? Find(string name) => runs.Find(t => t.Round == round && t.Scene == name);
            var on = Find("shadow");
            var off = Find("plain");
            if (on?.IntervalMs == null || off?.IntervalMs == null ||
                on.DrawCalls == null || off.DrawCalls == null || Find("paced") == null || Find("Skyway") == null)
            {
                complete = false;
                continue;
            }
            if (on.Valid && off.Valid) ShadowCostMs.Add(on.IntervalMs.P95 - off.IntervalMs.P95);
            drawsMatch &= on.DrawCalls.Median - off.DrawCalls.Median == Load?.Casters;
        }

        (Pass, Reason) = Decide();
        (bool?, string) Decide()
        {
            if (Swatches?.Pass == false || Shadow?.Pass == false) return (false, "기준 그림과 다릅니다.");
            if (Load?.Pass == false) return (false, "부하 장면의 구성이 기준과 다릅니다.");
            if (timedOut) return (null, "측정 시간 한도에 도달했습니다.");
            if (runs.Any(t => !t.Valid)) return (null, "창 상태나 수직 동기 설정으로 무효인 구간이 있습니다.");
            if (!complete || Load == null || Swatches == null || Shadow == null)
                return (null, "측정을 완료하지 못했습니다.");
            if (!drawsMatch) return (false, "그림자 그리기 횟수가 물체 수와 다릅니다.");
            if (software) return (null, "소프트웨어 렌더러이므로 성능 판정에서 제외합니다.");
            if (!reference) return (null, "기준 PC와 표시 조건을 충족하지 않습니다.");
            var baseline = runs.Where(t => t.Scene == "shadow");
            if (baseline.Any(t => t.Pass == null)) return (null, "기준 구간의 측정값이 부족합니다.");
            if (baseline.Any(t => t.Pass == false)) return (false, "프레임 간격 또는 CPU p95가 16.7 ms를 넘었습니다.");
            return (true, "두 회차 모두 프레임 간격과 CPU p95가 16.7 ms 이하입니다.");
        }
    }
}
