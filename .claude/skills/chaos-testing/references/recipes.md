# Chaos recipes

The verified targets are what `scaffold-chaos` renders. Versions and results are in the harness's
`docs/framework-matrix.md`, section "Chaos Toolkit". This page covers adapting them.

## Docker

- `CHAOS_CONTAINER` is the container name, as `docker ps` shows it.
- The job or machine running `chaos run` must reach the Docker daemon that runs the environment. That
  is the local daemon, or a remote one through `DOCKER_HOST`.
- To pause instead of stop, use `docker pause`/`docker unpause` in the method and the rollback.
  **Not verified.**

## Kubernetes

- `chaosk8s` uses the current kubectl context. Check it with `kubectl config current-context` before
  a run, because a wrong context breaks a different cluster.
- The template kills one pod (`qty: 1`). With two or more replicas, the tests should hold. To check
  that a full outage is noticed, use `all: true`, which was verified to deviate.
- The rollback is a wait for `kubectl rollout status`, because the Deployment recreates the pods itself.
- The namespace defaults to `default`. Add `ns: <namespace>` to the action's arguments when it differs.

## Toxiproxy

- Toxiproxy only affects traffic that goes through it. The application must already be configured to
  reach its dependency (for example its database) through a proxy, such as `DB_HOST=toxiproxy`
  with a proxy that listens on the database port and has the real database upstream. That wiring
  belongs to the test environment, not to the experiment.
- `CHAOS_PROXY` is the proxy's name. `TOXIPROXY_HOST` and `TOXIPROXY_PORT` locate its API (usually
  port 8474).
- The API refuses requests whose User-Agent looks like a browser. That only matters for manual
  checks: use `curl`, or `Invoke-RestMethod -UserAgent curl`.
- Other toxics in `chaostoxi.toxic.actions`, **not verified**: `create_bandwith_degradation_toxic`,
  `create_slicer_toxic`, `create_limiter_toxic`, `create_slow_connection_close_toxic`.

## Cloud (not verified)

There was no sandbox account, so none of these has been run. Before recommending one, say that it
is unverified. Install only after the user agrees, and pin the version in `chaos/requirements.txt`.

| Cloud | Extension |
|---|---|
| AWS | `chaostoolkit-aws` 0.35.1 |
| Azure | `chaostoolkit-azure` 0.17.0 |
| Google Cloud | `chaostoolkit-google-cloud-platform` 0.37.0 |

Read the extension's own documentation for its actions and their arguments, and write the method and
a rollback that undoes it in the same shape as the verified experiments, keeping the steady-state
probe and the `baseline-gate` control. Their last releases were in 2024. Credentials come from the cloud's usual environment variables or
CLI login, never from the experiment file. Use a sandbox account only.
