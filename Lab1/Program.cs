using System.Runtime.InteropServices;
using Lab1;

Console.OutputEncoding = System.Text.Encoding.UTF8; // box-drawing characters in the result output

try
{
    var o = new Options(args);
    switch (o.Command)
    {
        case "generate": DataTools.Generate(o); break;
        case "split": DataTools.Split(o); break;
        case "task1a": Task1a.Run(o); break;
        case "task1b": Task1b.Run(o); break;
        case "task1c": Task1c.Run(o); break;
        case "task2": Task2.Run(o); break;
        case "info": PrintInfo(); break;
        default: PrintHelp(); break;
    }
    return 0;
}
catch (Exception e)
{
    Console.Error.WriteLine($"Error: {e.Message}");
    return 1;
}

static void PrintInfo()
{
    string cpu = "unknown";
    if (OperatingSystem.IsWindows())
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        cpu = key?.GetValue("ProcessorNameString")?.ToString()?.Trim() ?? cpu;
    }
    Console.WriteLine($"CPU:                {cpu}");
    Console.WriteLine($"Logical processors: {Environment.ProcessorCount}");
    Console.WriteLine($"Total memory (GC):  {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1073741824.0:F1} GB");
    Console.WriteLine($"OS:                 {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
    Console.WriteLine($"Runtime:            {RuntimeInformation.FrameworkDescription}");
    Console.WriteLine("Physical cores, disk type and USB version: see README.md (PowerShell commands).");
}

static void PrintHelp()
{
    Console.WriteLine("""
        Lab 1 - Concurrency in practice

        Usage: Lab1 <command> [--option value ...]

          generate [--file numbers.txt] [--count 50000000] [--seed 42]
          split    [--file numbers.txt] [--parts 8] [--out parts]
          task1a   [--file numbers.txt] --threads N
          task1b   [--file numbers.txt] [--threads <logical CPUs>] [--version 1|2|3|all] [--repeat R]
          task1c   [--file numbers.txt] --workers N [--batch 10000] [--capacity 100 (0 = unbounded)]
          task2    --dir <folder on USB drive> --threads N
          info     print hardware / runtime information

        Common options:
          --csv results.csv        append each result to a CSV file
          --expected <file>        reference counts (default: numbers.expected.txt, made by generate)
          --total 50000000         expected number of values
        """);
}
