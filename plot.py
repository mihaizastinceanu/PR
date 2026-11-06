"""Draws the report charts from results.csv: time, speed-up and peak memory vs. number of threads.

Usage:  pip install matplotlib
        python plot.py [results.csv]
Charts are saved to the charts/ folder. Repeated runs of the same configuration are averaged
(time and memory) — task1b is drawn as a bar chart because it has a fixed number of threads.
"""
import csv
import os
import sys
from collections import defaultdict

import matplotlib.pyplot as plt

path = sys.argv[1] if len(sys.argv) > 1 else "results.csv"
os.makedirs("charts", exist_ok=True)

rows = list(csv.DictReader(open(path, newline="")))
data = defaultdict(lambda: defaultdict(list))  # (task, variant) -> {threads: [(time_ms, mem_mb)]}
for r in rows:
    data[(r["task"], r["variant"])][int(r["threads"])].append(
        (float(r["time_ms"]), float(r["peak_working_set_mb"]))
    )


def avg(xs):
    return sum(xs) / len(xs)


for (task, variant), by_threads in data.items():
    if task == "task1b":
        continue
    threads = sorted(by_threads)
    if len(threads) < 3:  # single-configuration experiments (task1c question 6) are reported as numbers
        continue
    times = [avg([t for t, _ in by_threads[n]]) for n in threads]
    mems = [avg([m for _, m in by_threads[n]]) for n in threads]
    base = times[0] if threads[0] == 1 else None
    speedup = [base / t for t in times] if base else None

    title = task + (f" ({variant})" if variant else "")
    fig, axes = plt.subplots(1, 3 if speedup else 2, figsize=(15 if speedup else 10, 4))
    axes[0].plot(threads, times, "o-")
    axes[0].set(title=f"{title}: time", xlabel="threads", ylabel="ms", ylim=(0, max(times) * 1.1))
    i = 1
    if speedup:
        axes[1].plot(threads, speedup, "o-", label="measured")
        axes[1].plot(threads, threads, "--", color="gray", label="ideal")
        axes[1].set(title=f"{title}: speed-up vs 1 thread", xlabel="threads", ylabel="x",
                    ylim=(0, max(speedup) * 1.3))
        axes[1].legend()
        i = 2
    axes[i].plot(threads, mems, "o-", color="tab:red")
    axes[i].set(title=f"{title}: peak memory", xlabel="threads", ylabel="MB", ylim=(0, max(mems) * 1.1))
    for ax in axes:
        ax.set_xscale("log", base=2)
        ax.set_xticks(threads, [str(n) for n in threads])
        ax.grid(True, alpha=0.3)
    fig.tight_layout()
    suffix = "" if not variant or variant == "batch=10000;capacity=100" else "_" + variant.replace(";", "_").replace("=", "")
    out = os.path.join("charts", f"{task}{suffix}.png")
    fig.savefig(out, dpi=120)
    print("saved", out)

# Task 1b: one bar per run
b = [r for r in rows if r["task"] == "task1b"]
if b:
    labels = [f"{r['variant']}\n#{i + 1}" for i, r in enumerate(b)]
    fig, ax = plt.subplots(figsize=(10, 4))
    colors = ["tab:red" if r["correct"] != "yes" else "tab:green" for r in b]
    ax.bar(labels, [float(r["time_ms"]) for r in b], color=colors)
    ax.set(title=f"task1b: time with {b[0]['threads']} threads (green = correct totals, red = wrong)",
           ylabel="ms")
    ax.set_yscale("log")
    fig.tight_layout()
    fig.savefig(os.path.join("charts", "task1b.png"), dpi=120)
    print("saved charts/task1b.png")
