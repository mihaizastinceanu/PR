# PR labs (Network Programming)

| lab | topic | folder |
|---|---|---|
| 1 | Concurrency in practice | this page, `Lab1/` |
| 2 | Coffee shop server on TCP sockets | [Lab2/README.md](Lab2/README.md) |
| 3 | LAN chat on UDP, no server | [Lab3/README.md](Lab3/README.md) |
| 4 | Message broker: HTTP + gRPC | [Lab4/README.md](Lab4/README.md) |

All labs: C# / .NET 8. Open `PR.sln` in Rider, or `dotnet build PR.sln -c Release`.

# Lab 1 – Concurrency in Practice (C# / .NET 8, JetBrains Rider)

One console program, `Lab1`. The first command-line argument picks the task, and options pick the configuration.
All threads are real OS threads (`System.Threading.Thread`).

## Requirements

- .NET 8 SDK (in Rider: *Settings → Build, Execution, Deployment → Toolset and Build*, or install from https://dotnet.microsoft.com/download/dotnet/8.0)
- About 1 GB of free disk space (numbers.txt is about 390 MB, and the 8 parts are the same size again)
- Python + matplotlib, only if you want the charts to be drawn automatically (`pip install matplotlib`)

## Build

In Rider, open `Lab1.sln`, choose the **Release** configuration and build (Ctrl+Shift+B).
**Always measure in Release.** Debug builds are several times slower.

From a terminal:

```
dotnet build Lab1/Lab1.csproj -c Release
```

The executable is `Lab1\bin\Release\net8.0\Lab1.exe`. Run it from the folder that contains `numbers.txt` (this folder).
In Rider, the run profiles in `Properties/launchSettings.json` already use this folder as the working directory.
To change the arguments, go to *Run → Edit Configurations → Program arguments*.

In the examples below, `Lab1` means `Lab1\bin\Release\net8.0\Lab1.exe`.

## 0. Data

```
Lab1 generate                       # numbers.txt: 50 000 000 ints in [-1 000 000, 1 000 000], seed 42
Lab1 split --parts 8 --out parts    # parts\part_1.txt ... part_8.txt, 6 250 000 lines each, in order
```

`generate` also writes `numbers.expected.txt`, which holds the reference counts. Every task compares its result with this
file and checks that the total is 50 000 000, then prints **CORRECT** or **WRONG**.

## Task 1a – counting with threads (file divided into parts)

```
Lab1 task1a --threads 1     # also 2, 4, 8, 16, 32, 64
```

The file (size L bytes) is divided into T byte ranges, `[L*i/T, L*(i+1)/T)`, and each thread opens the file itself and
reads only its own range. **Boundary rule:** a line belongs to the part where its *first byte* is.
A thread whose range does not begin right after a `'\n'` skips the partial line (the previous thread counts it). A line
that starts inside a range is read to its end, even past the range end. So each line is counted exactly once.
The code is in `NumberParser.CountRange`.

## Task 1b – three ways to count

```
Lab1 task1b --version all      # v1 three times, then v2 and v3; threads = logical processors
Lab1 task1b --version 1 --repeat 3
Lab1 task1b --version 2
Lab1 task1b --version 3
```

The array is loaded first, and this step is not included in the time.
- v1 uses shared counters with no synchronisation.
- v2 uses shared counters inside a `lock`.
- v3 gives each thread its own counters and adds them together after `Join`.

## Task 1c – producer and consumers

```
Lab1 task1c --workers 1     # also 2, 4, 8, 16, 32, 64
```

One reader thread uses `StreamReader.ReadLine` and puts `string[]` batches of 10 000 lines into a
`BlockingCollection` that holds at most 100 batches. `Add` blocks while the queue is full, and the workers block
while it is empty. At the end of the file the reader calls `CompleteAdding()`, and the workers stop once the queue is empty.
The program also prints how long the reader thread worked, which shows whether the reader is the bottleneck.
Options for question 6: `--batch 1`, `--capacity 0` (no size limit); `run-benchmarks.ps1 -Tasks 1c-q6` runs them.

## Task 2 – many files on a USB drive

1. Copy the `parts` folder to the USB drive, for example `E:\uni\parts`.
2. **Before every run:** eject the drive (Safely Remove), unplug it, and plug it back in.
3. Run one configuration:
   ```
   Lab1 task2 --dir E:\uni\parts --threads 1 --csv results.csv
   ```
   Repeat step 2 and then run with `--threads 2`. Repeat step 2 again and run with `--threads 4`.

   Or let a script guide you. It waits for you to replug the drive before each of the 3 runs:
   ```
   powershell -ExecutionPolicy Bypass -File .\run-task2.ps1 -Dir E:\uni\parts
   ```

Each file is read with one `File.ReadAllBytes` call into one `byte[]`, then parsed. Files are shared out round-robin,
so with 8 files the threads get 8/4/2 files each. The program prints the read time (and MB/s) and the parse time for
every file. Use these numbers to show whether the task is I/O-bound.

## Running all of Task 1 and drawing the charts

```
powershell -ExecutionPolicy Bypass -File .\run-benchmarks.ps1 -Repeats 3
python plot.py results.csv      # -> charts\task1a.png, task1b.png, task1c.png, task2.png
```

The measurements, charts and answers to all questions are in [REPORT.md](REPORT.md).

Each configuration runs as a separate process, so its peak memory is measured on its own.
Add `--csv results.csv` to any command to add its result to the table.

**Peak memory** is `Process.PeakWorkingSet64`, the peak physical memory of the process. `peakPrivate`
(`PeakPagedMemorySize64`) is printed too.

## Hardware description for the report

```
Lab1 info
Get-CimInstance Win32_Processor | Select Name, NumberOfCores, NumberOfLogicalProcessors
Get-CimInstance Win32_ComputerSystem | Select @{n='RAM_GB';e={[math]::Round($_.TotalPhysicalMemory/1GB,1)}}
Get-PhysicalDisk | Select FriendlyName, MediaType, BusType, Size
Get-CimInstance Win32_OperatingSystem | Select Caption, Version
dotnet --version
```

For the USB version of the flash drive and port, look in *Device Manager → Universal Serial Bus controllers*, or use
the USBTreeView tool.
