using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DesktopCheck;

internal sealed record PlayResult(string Game, int? ExitCode, string? Driver, bool? Vsync,
    string[] Warnings, string? Reason)
{
    public bool Abnormal => ExitCode != 0 || Reason != null;

    sealed record Output(string? Driver, bool? Vsync, string[]? Warnings);

    public static PlayResult Read(string game, int exitCode, string output)
    {
        try
        {
            var data = JsonSerializer.Deserialize<Output>(output, JsonSerializerOptions.Web);
            if (data?.Driver is "direct3d12" or "vulkan" && data.Vsync.HasValue)
                return new(game, exitCode, data.Driver, data.Vsync,
                    (data.Warnings ?? []).Select(SafeWarning).ToArray(), null);
        }
        catch (JsonException) { } // A terminated process can leave partial JSON.
        return new(game, exitCode, null, null, [], "No complete play result");
    }

    // The fullscreen warning can end with a native error containing a path.
    static string SafeWarning(string message) => message switch
    {
        "Graphics device restored. Reloaded images and fonts." or
        "This display requires VSync. Leaving VSync enabled." or
        "Some text could not be displayed. Check fonts and text boxes with render." or
        "Gamepad input unavailable. Keyboard input is still enabled." or
        "Audio output unavailable. Continuing silently until a device is available." => message,
        _ when message?.StartsWith("Could not switch fullscreen mode.", StringComparison.Ordinal) == true
            => "Could not switch fullscreen mode.",
        _ => "Warning details omitted for privacy"
    };
}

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
                var play = Play(game);
                result.Plays.Add(play);
                result.Save();
                Console.WriteLine(Results.ExitSummary(play));
                if (play.Abnormal) Console.WriteLine("확인하지 못한 항목은 s로 건너뛰고 다음 게임을 계속하세요.");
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
                    result.Answers[^1] = result.Answers[^1] with { Note = Note() };
                    result.Save();
                }
            }
        }
        return true;
    }

    static string? Note()
    {
        while (true)
        {
            string? input = Console.ReadLine();
            if (string.IsNullOrWhiteSpace(input)) return null;
            if (input.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase) ||
                input.Contains(Environment.MachineName, StringComparison.OrdinalIgnoreCase) ||
                Regex.IsMatch(input, @"[\\/@:]|(?i:serial|일련번호|s/n)|[A-Za-z0-9_-]{8,}|\d{4}|[a-zA-Z]{2,}\d{2,}"))
            {
                Console.WriteLine("이름, 경로 기호, 긴 영문이나 숫자 등 개인 정보로 보이는 내용이 있어 저장하지 않았습니다.");
                Console.Write("짧은 한글로 다시 입력하세요. Enter를 누르면 설명을 생략합니다. ");
                continue;
            }
            return input[..Math.Min(240, input.Length)].Trim();
        }
    }

    static PlayResult Play(string game)
    {
        string config = typeof(Controls).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        string target = OperatingSystem.IsWindows() ? "net10.0-windows" : "net10.0";
        string dll = Path.Combine("samples", game, "bin", config, target, game + ".dll");
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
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
            using var child = Process.Start(start)!;
            var output = child.StandardOutput.ReadToEndAsync();
            var discard = child.StandardError.BaseStream.CopyToAsync(Stream.Null);
            child.WaitForExit();
            discard.GetAwaiter().GetResult();
            if (interrupted) throw new OperationCanceledException();
            return PlayResult.Read(game, child.ExitCode, output.GetAwaiter().GetResult());
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            return new(game, null, null, null, [], "Could not run play");
        }
        finally
        {
            Console.CancelKeyPress -= Cancel;
            try { scratch?.Delete(recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine("SUNPOST의 임시 저장 폴더를 정리하지 못했습니다.");
            }
        }
    }
}
