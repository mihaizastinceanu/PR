# Laboratory Work 1 – Concurrency in Practice

**Student:** Zastinceanu Mihai, FAF-243
**Language:** C# 12 / .NET 8 (one console program, `Lab1`, every task selected by command-line parameters)

## 1. Repository

https://github.com/mihaizastinceanu/PR

Build and run instructions for every task are in [README.md](README.md). All raw measurements are in
[results.csv](results.csv); the charts are in [charts/](charts) and are redrawn by `python plot.py results.csv`.

## 2. Hardware and software

| Item | Value |
|---|---|
| CPU | Intel Core i7-10870H @ 2.20 GHz (Comet Lake, Hyper-Threading) |
| Physical cores / logical processors | **8 / 16** |
| RAM | 16 GB (15.8 GB usable) |
| Disk | Micron 2210 512 GB, NVMe SSD |
| USB flash drive | Transcend JetFlash 16 GB (VID 8564 / PID 1000), FAT32, USB 3 (SuperSpeed), connected to a USB 3.1 Gen 1 port of the Intel USB 3.1 xHCI controller; measured sequential read ≈ 112 MB/s (above the ≈ 40 MB/s limit of USB 2.0) |
| OS | Windows 11 Enterprise LTSC 2024, build 10.0.26100, x64 |
| Language / runtime | C# 12, .NET 8.0.33 (SDK 8.0.426), Release build, workstation non-concurrent GC |

## 3. Data

`Lab1 generate` writes `numbers.txt`: 50 000 000 random integers in [−1 000 000, 1 000 000], one per line
(`System.Random`, seed 42, 352 MB). While generating, it also counts the signs and saves them to
`numbers.expected.txt`; every task compares its result with these reference counts and with the total 50 000 000.

`Lab1 split --parts 8` splits the file, in order, into `part_1.txt` … `part_8.txt`, 6 250 000 lines each.

**Reference counts (the same in every task):**
negative = **25 005 087**, positive = **24 994 889**, zero = **24**, total = **50 000 000**.

Every run of Tasks 1a, 1b (versions 2 and 3), 1c and 2 printed exactly these counts (`correct = yes` in
`results.csv`). Only Task 1b version 1 is wrong, on purpose.

Peak memory = `Process.PeakWorkingSet64` (peak physical memory of the process). Every configuration runs in its own
process (`run-benchmarks.ps1`), so each peak is measured separately. Task 1a and 1c were run 3 times per configuration;
the charts show the averages.

---

## 4. Task 1a – counting with threads

The file (L bytes) is cut into T byte ranges `[L·i/T, L·(i+1)/T)`. Each thread opens the file itself, seeks to
its range and parses bytes directly (no strings). **Boundary rule:** a line belongs to the part that contains its
first byte. If the byte before the start of a range is not `'\n'`, the thread skips up to the next `'\n'` (the
previous thread owns that line). A line that starts inside the range is read to its end, even past the end of the
range. So every line is counted exactly once (code: `NumberParser.CountRange`).

![Task 1a](charts/task1a.png)

| Threads | 1 | 2 | 4 | 8 | 16 | 32 | 64 |
|---|---|---|---|---|---|---|---|
| Time, ms | 724.5 | 401.3 | 231.9 | 146.6 | **121.3** | 135.8 | 148.0 |
| Speed-up | 1.00 | 1.81 | 3.12 | 4.94 | **5.97** | 5.34 | 4.90 |
| Peak memory, MB | 25.8 | 26.1 | 26.9 | 27.6 | 30.5 | 34.7 | 40.9 |

## 5. Task 1b – three ways to count

The 50 000 000 numbers are loaded into an `int[]` first (not measured). Then 16 threads (= logical processors) each
count one slice of the array.

![Task 1b](charts/task1b.png)

| Version | Time, ms | Negative | Positive | Zero | Total | Correct |
|---|---|---|---|---|---|---|
| v1 shared, no sync – run 1 | 164.2 | 3 611 781 | 3 579 286 | 24 | 7 191 091 | **no** |
| v1 shared, no sync – run 2 | 155.5 | 3 576 412 | 3 544 075 | 24 | 7 120 511 | **no** |
| v1 shared, no sync – run 3 | 278.3 | 2 377 519 | 2 372 415 | 24 | 4 749 958 | **no** |
| v2 shared + `lock` | 3 171.0 | 25 005 087 | 24 994 889 | 24 | 50 000 000 | yes |
| v3 per-thread counters | **34.8** | 25 005 087 | 24 994 889 | 24 | 50 000 000 | yes |

Peak memory is ≈ 409 MB in all versions. It does not depend on the version: it is the 200 MB array plus a second
200 MB array for a moment while loading (`Array.Resize` at the end of `LoadAll` copies the array once).

## 6. Task 1c – producer and consumers

One reader thread reads the file with `StreamReader.ReadLine` and puts `string[]` batches of 10 000 lines into a
`BlockingCollection` with a capacity of 100 batches. `Add` blocks while the queue is full; the workers'
`GetConsumingEnumerable` blocks while it is empty. At end of file the reader calls `CompleteAdding()` (closes the
queue), and the workers stop when the queue is closed **and** empty. Each worker has its own counters, summed after `Join`.

![Task 1c](charts/task1c.png)

| Workers | 1 | 2 | 4 | 8 | 16 | 32 | 64 |
|---|---|---|---|---|---|---|---|
| Time, ms | 1733.0 | **1701.8** | 1745.6 | 1922.6 | 2289.8 | 2132.0 | 2445.0 |
| Speed-up | 1.00 | 1.02 | 0.99 | 0.90 | 0.76 | 0.81 | 0.71 |
| Peak memory, MB | 202.7 | 160.0 | 80.6 | 117.8 | 165.2 | 173.4 | 190.6 |

The program also prints how long the reader thread worked: **99–100 % of the total time** for every number of workers.
The whole run lasts exactly as long as the reader.

Extra runs for question 6:

| Configuration | Workers | Time, ms | Peak memory, MB |
|---|---|---|---|
| batch = 10 000, capacity = 100 (normal) | 4 | 1 745.6 | 80.6 |
| **batch = 1**, capacity = 100 | 4 | **50 988.7** (29× slower) | 35.8 |
| batch = 10 000, **unbounded** queue | 1 | 1 496.6 | **238.7** (bounded: 202.7) |
| batch = 10 000, **unbounded** queue | 4 | 1 762.4 | 76.9 |

### Answers – Task 1

**1. Where does the speed-up stop growing?** In Task 1a it grows up to **16 threads** (5.97×), which is the number
of logical processors, and drops after that. Up to 8 threads (= physical cores) it grows fast (4.94× at 8), then
from 8 to 16 it grows only a little (+21 %): threads 9–16 run on the second hardware thread of a core that is already
busy (Hyper-Threading). They share its execution units and caches, so they give much less than a whole core. The
speed-up is also lower than ideal even at 2–8 threads: memory bandwidth and the laptop CPU's turbo frequency dropping
when more cores are active.

**2. Why do 32 and 64 threads not help?** The machine can run only 16 threads at the same time. With 32 or 64
threads, the OS time-slices several threads on each logical processor. The total work stays the same, but we pay for
creating and scheduling more threads, context switches, and more seeks/read buffers. They are **slower**:
135.8 ms and 148.0 ms against 121.3 ms at 16.

**3. Does peak memory depend on the number of threads?** Only a little in 1a: 25.8 → 40.9 MB. Each thread has its own
256 KB read buffer, its own `FileStream`, and a thread stack and runtime data, so memory grows roughly linearly with
the thread count (≈ 0.24 MB per thread). The data itself is never loaded whole: each thread streams its part, so memory
does not depend on the file size.

**4. Ranking of Task 1b:** v3 (34.8 ms) < v1 (155–278 ms) < v2 (3 171 ms).
- **v3 per-thread counters** – fastest and **correct**. Each thread increments local variables kept in CPU
  registers. The threads share nothing until the end, when 16 small results are added after `Join`.
- **v1 unsynchronised** – **wrong**: it lost 86–90 % of the increments, and the total was different every run.
  `counter++` is three steps (read, add 1, write). Two threads read the same old value, and one write overwrites the
  other (lost update). It is also slow even though it has no lock. All 16 cores write to the same cache line,
  which bounces between cores (cache coherence traffic, "cache-line ping-pong").
- **v2 lock** – **correct** but slowest, about 90× slower than v3. Every one of the 50 million increments takes and
  releases the lock, and only one thread at a time can be inside. The work becomes serial, plus the lock overhead
  and contention.
- Zero is right even in v1 (24), because there are only 24 zeros, so two threads almost never update that counter
  at the same time.

**5. Task 1c vs Task 1a:** 1a is much faster: 121 ms at its best against 1 702 ms at best for 1c. Even 1a on
**one** thread (725 ms) beats 1c with any number of workers. In 1c, a **single** reader does the sequential part:
reading, decoding bytes into UTF-16 and allocating 50 million `string` objects. The workers only call `int.Parse`.
The reader is the bottleneck (it is busy 100 % of the run), so by Amdahl's law more workers cannot help. 1a has no
sequential part, because each thread reads and parses its own bytes. 1c **stops getting faster at 2 workers**
(1 → 2: 1733 → 1702 ms). From 8 workers on it gets slower: more threads compete for the queue's lock and wake each
other up, and the 16 logical processors are shared with the reader.
Memory follows the queue length. With 1–2 workers the reader is faster, so the queue stays full (100 batches ×
10 000 strings), and memory is 160–200 MB. With 4 workers the queue is almost empty (80 MB). With more workers each
one holds a batch in progress and its own allocation buffers and stack, so memory grows again.

**6. Batches of one line / unbounded queue:**
- **Batch of a single line:** 50 million queue operations instead of 5 000. Each one takes the queue's lock and
  can wake a waiting thread. Synchronisation, not counting, now dominates: **51 s instead of 1.7 s (29× slower)**.
  Memory is small (35.8 MB), because at most 100 single lines are waiting.
- **Unbounded queue:** the reader never waits. If the workers are slower than the reader, the queue grows without
  limit. With 1 worker, peak memory rose from 203 MB to 239 MB, and it would hold the whole file if the consumers
  were much slower (risk of running out of memory). The capacity limit is *back-pressure*: it slows the producer
  down to the consumers' speed. With 4 workers the consumers keep up, so the queue stays short either way
  (77 MB).

---

## 7. Task 2 – many files on slow storage

The 8 files were copied to `E:\uni\parts` on the USB drive. **Before every run the drive was ejected, unplugged and
plugged back in**, so nothing came from the file cache (`run-task2.ps1` waits for this before each run). Each
thread takes files round-robin (8 files → 8 / 4 / 2 files per thread). It reads each file with one
`File.ReadAllBytes` call into one `byte[]` and parses that buffer. The program prints the read time and the parse
time of every file separately.

![Task 2](charts/task2.png)

| Threads | 1 | 2 | 4 |
|---|---|---|---|
| Time, ms | 3 705.5 | 3 225.5 | **3 086.3** |
| Speed-up | 1.00 | 1.15 | 1.20 |
| Peak memory, MB | 245.4 | 379.2 | 380.0 |
| Total read throughput (352 MB / time) | 95 MB/s | 109 MB/s | 114 MB/s |

Per-file details (from the program's output):

| Threads | Read of one 44 MB file | Read speed per thread | Parse of one file |
|---|---|---|---|
| 1 | 387–397 ms | ≈ 112 MB/s | 66–81 ms |
| 2 | 481–847 ms | 52–92 MB/s (≈ 63 typical) | 67–72 ms |
| 4 | 395–2 144 ms | 20–111 MB/s | 67–75 ms |

With 1 thread: reading takes 8 × ≈ 393 ms = **3 142 ms (85 %)**, parsing takes 8 × ≈ 70 ms = **561 ms (15 %)**.

Peak memory grows with the thread count because each thread holds one whole 44 MB file in a `byte[]`, so more threads
mean more buffers alive at once. With 1 thread it is still several buffers (245 MB), because the garbage collector
does not free a finished 44 MB array immediately.

### Answers – Task 2

**1. USB vs Task 1a on one thread.** Task 1a, 1 thread, from the NVMe SSD: **725 ms**. Task 2, 1 thread, from USB:
**3 706 ms**, **5.1× slower**, for the same 50 M numbers and the same byte parser. The parsing itself is the same:
8 × 70 ms ≈ 0.56 s, which matches 1a's 0.72 s for parsing (1a also reads through the file cache). The extra ≈ 3 s is
waiting for the drive: 85 % of the time is reading at ≈ 112 MB/s, and only 15 % is computation. **On the USB drive
the work is I/O-bound.**

**2. Do more threads help?** Almost not: 4 threads give only **1.20×**. The total throughput stays at ≈ 110 MB/s
whatever the thread count. With 2 threads each one reads at ≈ 63 MB/s; with 4 the reads are almost served one after
another (read times 395, 761, 1123, 1492 ms, finishing one after the other). The threads only **share the same
bandwidth** of one device. The only gain is overlapping the small parse time (15 %) of one thread with the reads of
another; Amdahl's limit is 1 / 0.85 ≈ 1.18×, which is what we measured. Lecture 1's "I/O-bound work benefits from
concurrency" is true when the waits are independent and can overlap, e.g. many network requests to different servers,
each waiting on latency. Here there is one device with one channel, already used at its full speed by one thread.
More threads cannot make it transfer more bytes per second. On a flash drive they can even be worse, because the
drive has to switch between files.

---

## 8. Conclusion

- **CPU-bound:** Task 1a (file on the NVMe SSD, served from the file cache) and Task 1b. Evidence: the time
  goes down when we add threads, up to the number of cores (4.94× at 8) and logical processors (5.97× at 16). The
  CPU, not the disk, was the limit. Once all 16 logical processors are busy, more threads only add overhead
  (32 and 64 threads are slower).
- **Limited by one sequential part:** Task 1c. A single reader thread is busy 100 % of the time, so the workers wait
  for it and more workers do not help. The fix is to remove the sequential bottleneck (as 1a does), not to add threads.
- **I/O-bound:** Task 2 (USB drive). 85 % of the time is reading; the same parsing that takes 0.56 s takes 3.7 s
  in total because the drive delivers only ≈ 112 MB/s. The total throughput does not change with 1, 2 or 4 threads,
  so the speed-up is only 1.2×.
- **Synchronisation:** a shared counter without synchronisation is fast but wrong (race condition, lost updates). A
  lock makes it correct but 90× slower than necessary. The correct *and* fast design is not to share: each thread
  works on its own data, and the results are combined once at the end.

## 9. Control questions

1. **Physical core vs logical processor.** A physical core is a complete execution unit. A logical processor is a
   hardware thread: with Hyper-Threading one core has 2 sets of registers and runs 2 threads, which *share* the
   core's ALUs and caches. The OS sees 16 CPUs, but there are only 8 cores. In the 1a chart, the speed-up rises
   steeply up to 8 threads (4.94×) and only slowly from 8 to 16 (5.97×). The second hardware thread of a core adds
   about 20 %, not 100 %.
2. **No line counted twice or skipped.** A line belongs to the part that contains its first byte. A thread that
   starts in the middle of a line (the byte before its start is not `\n`) skips to the next `\n`. A thread finishes
   the line it is reading even if that goes past its end. The ranges `[L·i/T, L·(i+1)/T)` cover the file with no
   gaps and no overlaps, so each line start is in exactly one range. This is checked against the generator's
   reference counts in every run.
3. **How unsynchronised counters lose updates.** `Negative++` is: (1) load the value from memory into a register,
   (2) add 1, (3) store it back. Counter = 100. Thread A loads 100; thread B loads 100; A stores 101; B stores 101.
   Two increments, but the counter grew by one, so one update is lost. With 16 threads doing this millions of times,
   most increments are lost (we got 4.7–7.2 M instead of 50 M), and the result changes every run.
4. **Why per-thread counters beat a lock.** With a lock, every increment needs an atomic operation to take the
   lock (and sometimes the OS to put a thread to sleep), only one thread works at a time, and the lock's cache line
   moves between cores. Per-thread counters are local variables in registers. There is no synchronisation in the
   loop and nothing is shared, so all threads run fully in parallel. Only one synchronisation is needed at the end
   (`Join`) and 16 additions.
5. **"I/O-bound" for a USB drive vs a network server.** I/O-bound means the time is spent waiting for data, not
   computing. For the **USB drive**, the device itself is the bottleneck: it has one channel and a fixed bandwidth
   (tens of MB/s). Several threads only split the same bandwidth (and make the drive jump between files), so
   concurrency does not help. For a **server waiting on the network**, the waiting is *latency* on independent
   remote machines/connections, and the CPU and the link are idle while waiting. With many requests in flight, the
   waits overlap, so throughput grows with concurrency. Concurrency helps when the waits can overlap (network
   latency), not when one shared resource is saturated (the drive's bandwidth).
6. **Equal parts in advance vs a queue.** *Static division* (1a, 1b, 2) has no synchronisation while working and
   no extra copying. It is best when the parts take the same time (same size, same cost per item, idle cores), but
   one slow part delays everything. *Dynamic division with a queue* (1c) balances the load automatically: a free
   worker takes the next batch. It is best when items have different costs, when the amount of work is not known in
   advance, or when data arrives as a stream (it can only be read sequentially, e.g. network or a pipe). It costs
   queue synchronisation, and the producer can become a bottleneck.
