using System.Diagnostics;
using System.Text.RegularExpressions;

static class Shaders
{
    public static string Source(string variant)
    {
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Sprite.hlsl"));
        return variant switch
        {
            "syntax" => text.Replace("return atlas.Sample", "return @atlas.Sample"),
            "shader" => text.Replace("* input.tint;", "* input.tint * float4(0.2, 1, 1, 1);"),
            _ => text
        };
    }

    public static int Line(string error)
    {
        var match = Regex.Match(error, @"Sprite\.hlsl[:(](\d+)", RegexOptions.IgnoreCase);
        return match.Success ? int.Parse(match.Groups[1].Value) : 0;
    }

    public static (byte[] Vertex, byte[] Fragment, double Ms) Compile(string driver, string variant)
    {
        var temp = Directory.CreateTempSubdirectory("shader-");
        try
        {
            File.WriteAllText(Path.Combine(temp.FullName, "Sprite.hlsl"), Source(variant));
            var watch = Stopwatch.StartNew();
            byte[] CompileStage(string profile, string entry)
            {
                var start = new ProcessStartInfo("dxc")
                {
                    WorkingDirectory = temp.FullName, UseShellExecute = false, RedirectStandardError = true,
                    RedirectStandardOutput = true, CreateNoWindow = true,
                    ArgumentList = { "-T", profile, "-E", entry, "-DSDL_GPU=1", "-O3", "-Fo", "shader.bin" }
                };
                if (driver == "vulkan") start.ArgumentList.Add("-spirv");
                start.ArgumentList.Add("Sprite.hlsl");
                using var process = Process.Start(start)!;
                var errors = process.StandardError.ReadToEndAsync();
                var output = process.StandardOutput.ReadToEndAsync();
                if (!process.WaitForExit(30000))
                {
                    process.Kill();
                    throw new InvalidOperationException("Shader compiler timed out");
                }
                if (process.ExitCode != 0) throw new InvalidDataException(errors.Result + output.Result);
                return File.ReadAllBytes(Path.Combine(temp.FullName, "shader.bin"));
            }
            var vertex = CompileStage("vs_6_0", "VSMain");
            var fragment = CompileStage("ps_6_0", "PSMain");
            return (vertex, fragment, watch.Elapsed.TotalMilliseconds);
        }
        finally { temp.Delete(true); }
    }
}
