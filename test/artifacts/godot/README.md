# On-demand Godot Web smoke test

Run `test/artifacts/godot/check.sh` with Godot 4.7.2 and its non-threaded Web release template, the installed test/e2e packages and Chromium. Set `GODOT_BIN` and `BROWSER_EXECUTABLE` if needed.

The test imports its own trusted scene into a temporary directory, exports for Web and serves only the shell and allowed build files on loopback. It checks for zero initial engine requests, WebGL2, a GDScript reply to a real click, normal engine exit, canvas removal, focus recovery and another start in the original document. A browser without WebGL2 fails the test. Timings cover this fixture on the test machine.

This tests the embedding technique. It does not measure resource reclamation on a physical GPU or establish that a hosted runner is safe for untrusted code.

Godot 4.7.2 can report a WorkerThreadPool group allocation at shutdown despite returning exit code zero. The smoke test prints this specific engine diagnostic and fails on other page or engine errors. Set `STRICT_GODOT_EXIT=1` to fail on that diagnostic too. Keep the strict run and a memory soak test as release checks before enabling repeated production scene transitions.
