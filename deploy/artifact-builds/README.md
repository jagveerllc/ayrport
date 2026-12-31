# Offline build workers

This optional profile is for a trusted dispatcher that creates one isolated Kubernetes Job per attempt. Static projects need no worker. The manifests do not install a dispatcher, a storage broker, or cloud credentials. Keep managed builds off until a controller and these prerequisites are available.

## Installation boundary

Use a dedicated namespace, a node pool with the **gvisor** sandbox RuntimeClass, and a CNI that enforces NetworkPolicy. Set a per-pod PID limit on the sandbox nodes. Verify the sandbox cannot reach DNS, Internet, metadata, the node, other pods or the control plane. Some CNIs exempt node traffic from network policies. Require an additional host firewall or isolation at the node boundary in that case. A missing RuntimeClass or a failed isolation check must prevent scheduling. Never fall back to a regular container.

Review `isolation.yaml` before installation. The namespace has no services, Secrets, role bindings, external access or workload identity grants. Disable automatic sidecars, telemetry injection, service meshes and token injection here. Do not grant another NetworkPolicy access to this namespace. Additional policies can widen allowed traffic. Keep this namespace separate from the API, the hosted package processor and any agent with model access.

Only the trusted dispatcher may receive the `artifact-dispatch` role. Bind it to an identity outside the build namespace. Never bind the role to the sandbox account. Namespace Job creation is a privileged operation because the creator chooses the pod spec. The dispatcher must use the fixed renderer, never forward user JSON or expose raw Kubernetes operations. A separate trusted stager owns the claims. Neither the role nor a build worker should have access to other volumes.

## Approved images

Build reviewed images containing the runner at `/opt/ayrport/tools/build`. The images supply a fixed PATH, pinned tools and read-only dependencies. Preload images or use node image pulls without pod credentials. The image for `play-v1` must set `BROWSER_EXECUTABLE` inside the image. Do not use privileged mode, add a capability or disable browser sandboxing. The working directory, HOME and TMPDIR are the job's bounded, empty `/tmp`. Make sure each worker can run as UID and GID 10001 with no write access to its install.

### The filter for play-v1

A browser keeps a page apart from itself with a sandbox of its own, which works only if it may create a user namespace. The default filter of system calls holds that back from a container without capabilities, inside gVisor too. `play-seccomp.json` is that filter with three rules at its end, and only `play-v1` gets it:

- `clone` may create user, process and network namespaces, and no others.
- `unshare` may create a user namespace, and nothing else.
- `chroot`, which works only inside such a namespace.

Everything else stays as for the other recipes: gVisor, no capability, no new privileges, no network, a read-only system, and no `mount`, `setns` or `bpf`. A process with all rights in its own user namespace has none outside it.

The gateway hands Docker the file beside it. For Kubernetes, put it on every sandbox node as `ayrport/play-seccomp.json` in the kubelet's folder for filters, by default `/var/lib/kubelet/seccomp`. Without it the job doesn't start.

The rules before those three are Docker's own ([moby/profiles](https://github.com/moby/profiles/tree/main/seccomp) `seccomp` 0.3.0), as they are for a container without capabilities on x86-64 and ARM64. Never use Docker's file itself on Kubernetes: its conditions (`includes`, `excludes`) are ignored there, so it allows everything that they hold back.

### Pins

The operator supplies an immutable, read-only JSON map outside project storage. Each key is one of `web-v1`, `godot-v1` and `play-v1`. Each value is the complete approved registry image reference with a lowercase SHA-256 digest. Omit an entry to disable that profile. Reject requests for images, scripts, extra arguments, mounts or environment overrides. Do not place this file in a submitted project. Record the digest, recipe, source inventory and compiler versions with each attempt.

From the repository root, render a job for inspection with the dispatcher's private pins and a new server-generated UUIDv4.

```sh
python3 -I deploy/artifact-builds/render.py /etc/ayrport/images.json web-v1 \
  "$(python3 -c 'import uuid; print(uuid.uuid4())')"
```

The renderer prints JSON to stdout and never contacts a cluster. Run the offline policy tests with Python 3.10+ and PyYAML.

```sh
python3 -I deploy/artifact-builds/test_render.py
```

## Controller lifecycle

1. Authenticate the editor and lock the approved project revision and its asset hashes. Allocate an attempt ID, lease and deadline. Derive the resource suffix by removing hyphens from that ID.
2. The stager creates fresh, isolated claims named `input-<suffix>` and `output-<suffix>` with a reclaim policy of Delete. Hydrate the input using verified regular files only. Seal it read-only before scheduling. Use an empty writable filesystem for output. Never mount the originals, a shared cache, signed storage links or any credentials.
3. Create exactly the rendered `build-<suffix>` job. On a lost acknowledgement, fetch that identity and check the Kubernetes UID and attempt before accepting it. Never adopt another job. Workers cannot renew a lease or create another job. A retry after failure needs a new attempt and fresh claims.
4. On success wait for pod termination, then the trusted stager reads the output as untrusted input. Verify the full file inventory, hashes, quotas and declaration independently. To play a work, supply only that work and what to test as input, and collect a bounded report separately. Recheck the lease, revision and permissions before attaching results. No worker may publish, create a player session or alter the source.
5. On completion or cancellation close the lease first, reject late writes, delete the exact Job with a UID precondition and foreground propagation, and wait for its pod to disappear. Delete both per-attempt claims with their UID preconditions. Never reuse them. On restart reconcile each expired or abandoned lease using its recorded IDs. Treat a missing job or output as a failed attempt. Job deadlines and the five-minute completed-job TTL are backstops. **The Job TTL does not remove PVCs.** The controller must also run a periodic orphan sweep and alert on stuck deletion or quota pressure.

## Optional single-host gateway

For a small installation the alternative to a Kubernetes dispatcher is a private Linux build host running `gateway.py`. Use a dedicated disposable host with Python 3.10+, local Docker Engine 25+ at `/usr/bin/docker`, and the **runsc** runtime already configured. The gateway controls the local Docker daemon and must be treated as privileged. Keep it off the application and database hosts. Preload only reviewed worker images. The worker sees no Docker socket, service account or model token. A missing runtime or image fails the build.

1. Install this repository on the host. Mount the trusted image pins and a randomly generated, high-entropy, 32–256 character bearer token as read-only files accessible only to the service identity. Allocate an owner-only scratch directory on a dedicated local filesystem with a 1 GiB quota. Use one gateway process per host with automatic restart and a memory limit for the gateway itself.
2. Launch the command below. Bind a private **HTTPS** reverse proxy to this host and forward only authenticated POST requests from the Ayrport API to `127.0.0.1:9047/web-v1`, `127.0.0.1:9047/godot-v1` and `127.0.0.1:9047/play-v1`. Use an authenticated private network or mutual TLS, preserve Content-Length and Authorization, reject chunked or compressed bodies, cap uploads at 128 MiB and bound connections, headers and request time. Set a 230 second upstream timeout. Disable caching and request-body, header and response-body logging. Never expose this internal endpoint to browsers.
3. Set `ArtifactBuilds__Gateway` to the private HTTPS base URL ending in a slash. Inject `ArtifactBuilds__Token` into the API from the same protected secret. Leave both unset when managed builds are off.

```sh
python3 -I deploy/artifact-builds/gateway.py /etc/ayrport/images.json \
  /run/secrets/ayrport-build-token /var/lib/ayrport-builds
```

One authenticated attempt runs at a time. A busy gateway returns HTTP 429. Without an image for `play-v1`, Studio only checks what the AI model wrote as a file, and says so. A source or output archive may contain up to 1,000 regular, stored files, at most 64 MiB each, with 128 MiB total including ZIP headers. The input mount is read-only. Output stays in a 128 MiB tmpfs. The gateway bounds the worker's output stream, independently checks paths, file types and checksums, and serializes a fresh stored archive for Ayrport. Worker logs are discarded, but for up to 1,500 characters about what is wrong with the project: they are the plain-text body of a 422 answer, and Ayrport shows them to the person who asked for the build. The 205 second deadline and forced removal apply even when the client disconnects. On restart the gateway reconciles private attempt directories before accepting traffic. No tool should reuse these directories.

Run `python3 -I deploy/artifact-builds/test_gateway.py` for local HTTP tests with a fake worker. These tests do not certify a live runsc host. Before enabling service, verify image pinning, resource limits, lack of outbound access, cancellation cleanup and the complete build-to-browser path on the actual installation.
