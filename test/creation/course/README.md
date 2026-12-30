# Ember Pass

Wave 0.4 is a disposable, standalone prototype. All course data, art and meshes
are original to this experiment. The renderer projects 3D geometry onto a 2D
canvas. It uses one detail level, with a cap on pixel density and draw distance.
The game needs no packages, account, storage, production editor or API.

From this directory run `python3 -m http.server 8080 --bind 127.0.0.1` and open
<http://127.0.0.1:8080/>. For a phone on a trusted local network, replace
`127.0.0.1` in both places with this computer's LAN address. Serve only this
directory and stop the server after the trial.

Tap or drag anywhere along the width of the track, or steer with the arrow keys
or A and D. Forward motion is automatic. Collect at least three diamonds by
the finish. Hold left into the split to take the fast route. Pause with the
button or Escape. At the finish, restart or retry from the merge.

## Smoke check

With Python Playwright and Chromium installed, run `python3 smoke.py`. The test
serves two loopback origins on ephemeral ports. A sandboxed cross-origin frame
reports the finish to the exact parent origin. The harness checks origin, source
window, random nonce and result shape. It also tests touch steering, checkpoint
recovery, restart, desktop steering and pause. This narrow experiment grants
no platform services.

## Device report

**Physical trial pending.** A Linux headless Chromium 156 run at 390 × 844 with
emulated touch cleared the shortcut with four diamonds and restarted. Two
steering touches registered and zero were cancelled. Of 713 gameplay frame
intervals, 75.9% were at most 33⅓ ms, with p95 of 66.7 ms. This short software
test fell below the proposed 95% threshold. It cannot establish phone
performance, actual mistaps, heat or player feedback.

| Device and browser | Finish and restart | Frames / p95 / % at 30+ fps | Touch errors and player comments | Heat, memory and resume |
| --- | --- | --- | --- | --- |
| Modest Android phone, Chrome | Pending | Pending | Pending | Pending |
| iPhone, Safari | Pending | Pending | Pending | Pending |

For each device, reload once and play one-handed for five minutes of active
gameplay across restarts. Try both routes and background and resume once.
Pause to read cumulative frame and touch counters. Timing uses consecutive
animation frame timestamps during play, excluding paused time. The run clock
caps physics steps at 100 ms, so use a separate timer for active play.
Record unintended steering and missed taps by observation alongside browser
cancellations. Ask what felt difficult and what the player tried on replay.
Record model, OS, browser version, heat, memory trend and any lost progress.
Keep feedback anonymous. Hold the 3D pilot until real trials meet the frame
budget and the control and restart checks pass.
