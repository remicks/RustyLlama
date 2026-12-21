# Compare local model performance without changing the workload

Use this only when you are ready to benchmark. It does not start a model, change
a profile, collect chat history, or run in the background. Do not start it during
Gaming Mode. Keep the same runtime/model already working on Vulkan; if a run
falls back to CPU or changes adapter, label it invalid instead of comparing it.

1. Define exactly one difference between A and B (for example, one runtime option).
   Record runtime version, model + quantization, backend/adapter, acceleration,
   context, prompt version, output limit, temperature, seed if supported, cache
   policy, and GPU driver. Write down prompt/output token counts too. Do not
   copy prompts, machine paths, keys, or conversation content into any report.
2. Use a new chat without saved context, media or web search. Paste the same
   synthetic prompt into each trial. Run one warm-up per configuration; exclude
   it from the results. Alternate A/B and B/A, collecting at least three valid
   trials each. Do not mix warm trials with cold model start times.
3. Record first-token delay from Send to the first non-empty generated token
   (not the status animation), and generation tokens/sec from backend output
   tokens and its decode interval. If a backend cannot expose these timestamps
   or counts, mark that metric unavailable instead of estimating it from the
   whole request. Record median GPU use over the same decode interval from the
   same adapter/counter (compute engine rather than mixing a 3D counter with
   total utilization). Keep clocks/power plan and other GPU workloads matched.
4. Report median plus min–max for each metric and sample count. Include rejected
   trials and why. If repeat-to-repeat variation covers the apparent gain, call
   it inconclusive. For startup tuning run a separate cold test with the same
   warm/cold state per pair; don't substitute cold start for first-token delay.

| Trial | Config | Prompt tokens | Output tokens | First token (ms) | Decode tokens/s | GPU compute (%) | Valid / reason |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 1 | A | | | | | | |
| 2 | B | | | | | | |
| 3 | B | | | | | | |
| 4 | A | | | | | | |
| 5 | A | | | | | | |
| 6 | B | | | | | | |

No performance claim is made until the matched runs are collected.
