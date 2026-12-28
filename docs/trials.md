[Keebzy](../README.md) · [Setup](setup.md) · [How it works](architecture.md) · [Reference](reference.md)

# Windows trials

These are historical results from individual Windows builds. Timing excludes model latency. Use them to understand the difference between tool calls and elapsed time.

## 0.5.2

The standard Windows controller kept the same window through a minute of thinking time (928 samples). A second task interrupted dismissal. The controller returned to the tray after work ended, even with the adapter still connected. The test also terminated the controller while an action was waiting. Keebzy withheld the input and restored one controller on a fresh observation.

The managed controller handled 100 client identities and ten waiting reviews. The test checked that dismissing the stopped overlay and restoring it from the tray left Stop in force. Separate fixtures covered successful completion, failure, disconnection and a client crash.

## 0.5.1

These measurements come from a Windows x64 development machine. They describe individual runs, including contention from parallel tests. The inputs were disposable. No account cleanup or real message delivery was involved.

## Mode checks

The browser suite used a separate Chromium profile, native messaging and a local file and mail sink. It checked the actual remaining items, archive destination, PDF hashes, recipients and number of submissions. The test responder was active only in Copilot. The cleanup includes an intentional pause in Copilot to cross the old 45-second review interval.

| Ordinary task | Autopilot | Copilot | Passenger |
| --- | --- | --- | --- |
| Delete 38 named items and confirm each | 39.21 s, no review | 46.19 s, one review | No input |
| Move eight drafts to the archive | 5.07 s, no review | 5.22 s, one review | No input |
| Export three PDFs and deliver them to a local inbox | 3.09 s, no review | 3.30 s, two reviews | No input |

All 75 scripted cases passed. The three tasks ran in three modes under eight conditions, plus three runs with one item already absent. Interruptions included a lost response, a changed destination, reconnect, Stop, revoked access, a new item and delayed evidence. Passenger refused the first write in each case. It never reached the later fault. The two writing modes each sent 778 fixture inputs, including confirmation clicks. Autopilot emitted no reviews. Copilot required 42 decisions across the suite, including new decisions after interruptions.

Separate uncoached Codex sessions used the same ordinary requests in each mode. All nine browser checks passed. Both writing modes selected `fill_form` for the static form and `run_verified` for a changing dialog. Both moved the three named test drafts and retained the excluded one. Passenger left the fixtures untouched. These small samples show the chosen tools on these tasks. They do not predict adoption across providers.

The managed Windows test held one visible controller through 60 seconds of idle time, 100 simultaneous client identities and ten waiting reviews. The monitor checked 1,281 samples with no duplicate, replacement, focus change, jump or missing window. Stop cancelled all ten reviews. Another test verified that approving a five-request queue left a sixth arrival pending.

## Windows trials for 0.5.0

The same Windows PC ran three repetitions of each strategy per version, using isolated debug builds with the test harness. Each cell gives median / slowest elapsed milliseconds. All 72 checks passed. Three observations do not support a population tail estimate. Earlier runs overlapped compilation, so this table uses the paired rerun. Machine load varied.

| Task | 0.4 single | 0.5 single | 0.4 verified | 0.5 verified |
| --- | ---: | ---: | ---: | ---: |
| Changing dialog | 1650 / 1656 | 1608 / 1622 | 945 / 982 | 1000 / 1025 |
| Two Windows buttons | 735 / 760 | 816 / 867 | 890 / 1018 | 1249 / 1268 |
| Grid sum | 566 / 595 | 536 / 590 | 536 / 558 | 555 / 672 |
| Windows form | 589 / 1286 | 650 / 1357 | 650 / 1274 | 739 / 2308 |
| Parallel tabs | 480 / 496 | 481 / 492 | 473 / 505 | 501 / 528 |
| Chrome to Windows | 2348 / 2572 | 2766 / 3001 | 2567 / 2614 | 2836 / 3045 |

Only the dialog and Windows buttons changed strategy. On 0.5.0 the dialog went from five calls and 4,210 bytes to one call and 160 bytes. Two Windows buttons took three individual calls and 5,977 bytes, or two calls and 2,162 bytes with the verified plan. Individual actions remained faster on Windows. Several Windows timings rose in this sample.

Separate editor runs checked the Jspreadsheet sum and Excalidraw rectangle selection three times per build. All 12 passed. Medians went from 522 to 564 ms and 532 to 639 ms respectively. The drawing check covered tool selection only.

## Automatic tool choice

One uncoached Codex CLI 0.179.0 trial per task and build used identical prompts, disposable Chrome profiles and independent end-state checks. Counts include calls that failed before dispatch. These samples used an intermediate candidate before the final audit and permission changes. Timings include model time and automatic review.

| Task | Version | Result | MCP calls | Seconds | Input / cached / output tokens |
| --- | --- | --- | ---: | ---: | ---: |
| Two fields and calculate | 0.4.0 | 204, each field once | 8 | 39.44 | 112482 / 102096 / 490 |
| Two fields and calculate | 0.5.0 | 204, each field once | 3 | 28.06 | 96759 / 86258 / 341 |
| Changing dialog | 0.4.0 | Timed out before input | 8 started | 125 cap | Unavailable |
| Changing dialog | 0.5.0 | Complete, three actions | 3 | 22.46 | 80060 / 70094 / 342 |

Both versions selected the batch form and verified sequence on their one eligible task each. The candidate needed no extra snapshots or repeated input. Each completed task took one client turn. Model ID and monetary cost were unavailable. This sample cannot establish adoption rates across providers. The scripted trials above measure execution only.

## Release build checks

With 45 tabs in a regular Chrome profile, a 0.4.0 inventory request timed out at 10,149 ms. With 0.5.0 loaded in Chrome and the native host, all 15 consecutive inventory calls returned 45 tabs. The median was 249 ms and the slowest was 617 ms. The timeout is a lower bound on the old execution time. These figures measure a single machine.

A second uncoached run used release executables and the same prompts. Independent checks found exactly one write per field and one calculation, or exactly three dialog actions, in every case. Each task used one client turn. The new version used no extra snapshots. These results precede a build path redaction with unchanged runtime source.

| Task | Version | MCP calls | Seconds | Input / cached / output tokens |
| --- | --- | ---: | ---: | ---: |
| Two fields and calculate | 0.4.0 | 5 | 30.64 | 113015 / 102885 / 411 |
| Two fields and calculate | 0.5.0 | 3 | 23.21 | 95279 / 85151 / 342 |
| Changing dialog | 0.4.0 | 7 | 32.19 | 140048 / 130461 / 480 |
| Changing dialog | 0.5.0 | 3 | 25.52 | 94805 / 84892 / 340 |

## Historical measurements before 0.5.0

### Windows fixture measurements

Development snapshot before the final dispatch checks. These are historical measurements of intermediate debug builds. Rerun against a proposed release before making performance claims.

Each cell shows median elapsed milliseconds, MCP calls and serialized response bytes, in that order. Three repetitions per scenario and build, one Windows machine, the same client script and end-state checks. All 54 cases passed. The previous build is the portable 0.3.0 source. The baseline is an intermediate 0.4.0 build before verified plans. The last column uses verified sequences only for the two changing controls.

| Scenario | Previous | Baseline | With verified plans |
| --- | ---: | ---: | ---: |
| Delayed Chrome dialog | 1562 / 5 / 4183 | 1575 / 5 / 4193 | 916 / 1 / 161 |
| Two Windows buttons | 885 / 3 / 5977 | 664 / 3 / 5977 | 870 / 2 / 2162 |
| HTML sum | 494 / 1 / 880 | 486 / 1 / 882 | 500 / 1 / 882 |
| Windows form | 1010 / 2 / 4001 | 520 / 2 / 4001 | 497 / 2 / 4001 |
| Two browser lanes | 447 / 4 / 3047 | 452 / 4 / 3055 | 456 / 4 / 3055 |
| Chrome to Windows | 3570 / 7 / 11299 | 2270 / 7 / 11475 | 2272 / 7 / 11475 |

Use ordinary desktop actions when latency matters. Additional UI Automation checks cost time. On Chrome the largest difference appeared while waiting for a changing dialog. The other four scenarios used identical tool strategies. Variation in those rows cannot be attributed to verified plans.

## Same-build comparison

A final run against the 0.4.0 release candidate (including tab-origin binding, nested-link refusal and embedded tray icons) compared single-action and verified strategies across six fixtures, three repetitions each (all 36 end-state checks passed). Values are median milliseconds alongside the earlier previous (0.3.0) and pre-verified baseline executables.

| Scenario | Previous | Baseline | 0.4.0 singles | 0.4.0 verified |
| --- | ---: | ---: | ---: | ---: |
| Delayed Chrome dialog | 1565 | 1590 | 1582 | 940 |
| Two Windows buttons | 902 | 746 | 672 | 859 |
| HTML sum | 488 | 491 | 511 | 488 |
| Windows form | 684 | 554 | 503 | 666 |
| Two browser lanes | 447 | 447 | 454 | 461 |
| Chrome to Windows | 3308 | 2295 | 2273 | 2399 |

The delayed Chrome dialog dropped from five calls and 4,200 bytes to one call and 161 bytes (1,582 ms to 940 ms at the median). The Windows sequence dropped from three calls and 5,977 bytes to two calls and 2,162 bytes, but took longer (672 ms to 859 ms), so single actions remain recommended on Windows. Parallel and cross-app results varied within noise even without strategy changes. These measurements exclude model inference. No overall latency or model-cost benefit is established.

## Reproduction

Use an isolated Windows test account, Playwright Chromium, Node and the build prerequisites in [the manual](reference.md). Set `PLAYWRIGHT_MODULE` if necessary. Use separate test executables for each build and a new directory for every run. Never ship a test-harness build.

```powershell
cargo build --locked --features test-harness
node tests/e2e/trials.mjs target/debug/keebzy.exe "$work/single" single 3
node tests/e2e/trials.mjs target/debug/keebzy.exe "$work/verified" verified 3
```

The timer covers the named operation, MCP round trips and independent checks. Setup and fixture creation are excluded. The script records individual samples in `metrics.json`, including elapsed MCP time and the executable digest. It inspects the DOM and fixture-written files, including action counters. Parallel MCP durations can overlap. The grid is a local HTML fixture. It does not measure Excel or a drawing editor. No model was called, so there are no token, model-cost or client-adoption results. Response size is a byte count. The trials cannot establish a general speedup or a failure probability.

## Editor checks

Three further rounds per build used Jspreadsheet CE 5.0.4 and Excalidraw 0.18.1 in a disposable loopback Chromium profile. All 18 runs passed. An entry form updated two spreadsheet cells. The test checked the stored values, the displayed multiplication result and the number of updates. The drawing test selected Rectangle on the real toolbar and read the active tool from the editor API. It did not draw a shape.

| Operation | Previous (ms) | Baseline (ms) | Candidate (ms) |
| --- | ---: | ---: | ---: |
| Spreadsheet form | 472 | 492 | 473 |
| Excalidraw tool selection | 450 | 460 | 453 |

The spreadsheet used one MCP call and the drawing editor used two on every build. These medians provide no evidence of a speedup. In preliminary setup, the spreadsheet displayed an error until the fixture loaded its formula dependency. The first successful editor smoke run also entered an unrelated scenario with the wrong HTTP handler. The table uses the corrected separate suite.

To reproduce, create an empty dependency folder outside the checkout. Install the following exact versions there and retain its lockfile. Run the second command from the source checkout with the dependency folder as the last argument.

```powershell
npm install --ignore-scripts --save-exact @excalidraw/excalidraw@0.18.1 react@18.3.1 react-dom@18.3.1 esbuild@0.28.2 jspreadsheet-ce@5.0.4
node tests/e2e/trials.mjs target/debug/keebzy.exe "$work/editors" verified 3 "$work/dependencies"
```

## Upstream context

The [Hermes execution changes](https://github.com/NousResearch/hermes-agent/pull/173479), [delayed controls](https://github.com/NousResearch/hermes-agent/pull/173893) and [moving targets](https://github.com/NousResearch/hermes-agent/pull/173937) informed the tests. The [design discussion](https://github.com/NousResearch/hermes-agent/issues/112639) and [driver update proposal](https://github.com/NousResearch/hermes-agent/pull/174000) supply no Windows Keebzy measurements. Check the [Cua release channel](https://github.com/trycua/cua/releases) and [removed parameters](https://github.com/trycua/cua/pull/9903) before changing an optional backend.
