using System.Text;

namespace DesktopCheck;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (Console.IsInputRedirected) Console.InputEncoding = Encoding.UTF8;
        string mode = args.FirstOrDefault() ?? "both";
        bool quick = args is ["measure" or "scene3d", "--quick"];
        bool answersOnly = args is ["controls", "--answers-only"];
        if (mode is not ("both" or "measure" or "controls" or "scene3d") || args.Length > 1 && !quick && !answersOnly)
        {
            Console.Error.WriteLine("사용법  dotnet run --project tests/DesktopCheck -c Release [-- measure | -- controls | -- scene3d]");
            return 2;
        }
#if WINDOWS
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
#endif
        Console.WriteLine("저장소 루트에서 실행하세요. 결과는 현재 폴더의 새 JSON 파일에 저장됩니다.");
        if (mode == "scene3d")
            Console.WriteLine("3D 화면 확인과 측정에 최대 90초가 걸립니다. 창을 가리거나 최소화하지 마세요.");
        else if (mode != "controls") Console.WriteLine("1920×1080 창을 확인한 뒤 최대 3분 동안 측정합니다. 창을 가리거나 최소화하지 마세요.");
        if (mode is "both" or "controls") Console.WriteLine("조작 확인은 세 게임에서 약 5분이 걸립니다. SUNPOST는 임시 저장 공간을 사용합니다.");
        var result = new Results(quick, answersOnly);
        try
        {
            if (mode == "scene3d")
            {
                using (var scene = new Measure(result)) scene.RunScene3D();
                result.Completed = true;
                result.Save();
                result.Summary();
                return 0;
            }
            using (var measure = new Measure(result))
            {
                measure.Prepare(mode == "controls");
                Console.WriteLine($"{result.Cpu}   {result.Gpu}   {result.Resolution}   {result.RefreshHz} Hz");
                if (result.Software)
                    Console.WriteLine("\n████████████████████████████████████████\n  경고! 소프트웨어 렌더러입니다. 성능 판정 제외\n████████████████████████████████████████\n");
                result.Save();
                if (mode != "controls") measure.Run();
            }
            result.Completed = mode == "measure" || Controls.Run(result);
            result.Save();
            result.Summary();
            return 0;
        }
        catch (Exception e)
        {
            if (result.Scene3D != null && e is not (IOException or UnauthorizedAccessException))
                result.Save();
            Console.Error.WriteLine($"실행 중단 ({e.GetType().Name}). 저장된 응답과 측정은 유지됩니다.");
            result.Summary();
            return 1;
        }
    }
}
