using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;

namespace DesktopCheck;

internal static class Controls
{
    static readonly (string Game, string[] Items)[] Checklist =
    [
        ("Relay", [
            "VSync를 켠 상태에서 이동할 때 화면이 끊기거나 찢어지지 않는지 확인해 주세요.",
            "Alt+Enter로 전체 화면에 들어갔다가 창으로 돌아오세요.",
            "다른 창으로 전환한 뒤 돌아와 조작해 보세요.",
            "창을 최소화했다가 복원해 보세요.",
            "창 크기를 바꿔 화면 비율을 확인해 주세요.",
            "배율이 다른 모니터로 창을 옮겨 보세요. 모니터가 하나면 건너뛰세요.",
            "한/영 키로 한글 입력 상태를 만든 뒤 WASD로 움직여 보세요.",
            "게임패드를 연결하고 움직인 뒤 뽑아 보세요. 없으면 건너뛰세요.",
            "아이템을 모을 때 효과음이 제때 나고 끊기지 않는지 확인해 주세요.",
            "M으로 음소거한 뒤 다시 켜 보세요.",
            "재생 장치를 바꾸고 효과음을 확인해 주세요. 다른 장치가 없으면 건너뛰세요."
        ]),
        ("Sunpost", [
            "A와 D로 움직이고 Space로 점프해 보세요.",
            "일시 정지 버튼을 클릭하고 다시 진행해 보세요.",
            "F5로 임시 저장하고 이동한 뒤 F9로 불러와 위치를 확인해 주세요.",
            "저장 안내의 한글과 화면 글자가 선명하고 깨지지 않는지 확인해 주세요."
        ]),
        ("Skyway", [
            "VSync를 켠 상태에서 이동할 때 화면이 끊기거나 찢어지지 않는지 확인해 주세요.",
            "일시 정지 버튼을 클릭해 멈춘 뒤 다시 진행해 보세요."
        ])
    ];

    public static bool Run(Results result)
    {
        Console.WriteLine("y 정상 / n 이상 / s 건너뜀 / q 저장 후 종료");
        if (result.AnswersOnly) Console.WriteLine("입력 시험용 모드입니다. 게임은 열지 않습니다.");
        foreach (var (game, items) in Checklist)
        {
            Console.WriteLine($"\n{game.ToUpperInvariant()}");
            foreach (string task in items) Console.WriteLine($" • {task}");
            if (!result.AnswersOnly)
            {
                Console.WriteLine("Enter로 시작하세요. 확인 후 Esc로 게임을 닫고 답하세요. 종료하려면 q를 입력하세요.");
                if (Console.ReadLine()?.Trim().ToLowerInvariant() is null or "q") return false;
                Play(game);
            }
            foreach (string task in items)
            {
                string? code;
                do
                {
                    Console.Write($"{task} [y/n/s/q] ");
                    code = Console.ReadLine()?.Trim().ToLowerInvariant();
                    if (code is "q" or null) return false;
                } while (code is not ("y" or "n" or "s"));
                result.Answers.Add(new(game, task, code, null));
                result.Save();
                if (code == "n")
                {
                    Console.Write("증상 한 줄 (이름, 경로, 일련번호 제외, Enter로 생략) ");
                    result.Answers[^1] = result.Answers[^1] with { Note = Note(Console.ReadLine()) };
                    result.Save();
                }
            }
        }
        return true;
    }

    static string? Note(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        if (input.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase) ||
            input.Contains(Environment.MachineName, StringComparison.OrdinalIgnoreCase) ||
            Regex.IsMatch(input, @"[\\/@:]|(?i:serial|일련번호|s/n)|[A-Za-z0-9_-]{8,}|\d{4}|[a-zA-Z]{2,}\d{2,}"))
        {
            Console.WriteLine("개인 정보가 포함될 수 있어 설명을 저장하지 않았습니다.");
            return null;
        }
        return input[..Math.Min(240, input.Length)].Trim();
    }

    static void Play(string game)
    {
        string config = typeof(Controls).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        string target = OperatingSystem.IsWindows() ? "net10.0-windows" : "net10.0";
        string dll = Path.Combine("samples", game, "bin", config, target, game + ".dll");
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            ArgumentList = { dll, "play", "--renderer", "sdl", "--vsync", "true" }
        };
        DirectoryInfo? scratch = null;
        // Ctrl+C also reaches the foreground play process. Let it finish before removing its slot.
        bool interrupted = false;
        void Cancel(object? sender, ConsoleCancelEventArgs e) { interrupted = true; e.Cancel = true; }
        Console.CancelKeyPress += Cancel;
        try
        {
            if (game == "Sunpost")
            {
                scratch = Directory.CreateTempSubdirectory("desktop-check-");
                start.Environment["SUNPOST_DESKTOP_CHECK"] = scratch.Name;
            }
            using var child = Process.Start(start) ?? throw new InvalidOperationException();
            child.WaitForExit();
            if (interrupted) throw new OperationCanceledException();
            if (child.ExitCode != 0) throw new InvalidOperationException($"{game} 실행 실패");
        }
        finally
        {
            Console.CancelKeyPress -= Cancel;
            scratch?.Delete(recursive: true);
        }
    }
}
