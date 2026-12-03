using System.Diagnostics;

if (args.Contains("--child"))
{
    await Task.Delay(TimeSpan.FromMinutes(2));
    return;
}

Console.Write(new string('x', 36_000));
Console.WriteLine($"\nstdout: {args.FirstOrDefault()}");
Console.Error.WriteLine("stderr: fixture is running");
if (args.Contains("--spawn-child"))
{
    var start = new ProcessStartInfo(Environment.ProcessPath!)
    {
        UseShellExecute = false,
        CreateNoWindow = true
    };
    start.ArgumentList.Add("--child");
    using var child = Process.Start(start);
    Console.WriteLine($"child: {child!.Id}");
}
Console.WriteLine(File.Exists("marker.txt") ? "working-directory: OK" : "working-directory: missing");
if (args.Contains("--wait"))
    await Task.Delay(TimeSpan.FromMinutes(2));
