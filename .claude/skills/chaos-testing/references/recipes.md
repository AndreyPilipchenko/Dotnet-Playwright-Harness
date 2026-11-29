# Chaos recipes

The verified targets are what `scaffold-chaos` renders. Versions and results are in the harness's
`docs/framework-matrix.md`, section "Chaos Toolkit". This page covers adapting them.

## Docker

- `CHAOS_CONTAINER` is the container name, as `docker ps` shows it.
- The job or machine running `chaos run` must reach the Docker daemon that runs the environment. That
  is the local daemon, or a remote one through `DOCKER_HOST`.
- To pause instead of stop, use `docker pause`/`docker unpause` in the method and the rollback.
  **Not verified.**

## Starting the application on the runner

`chaos.yml` tests an environment that already runs. If the application can start with
`docker compose` on the runner, the experiment's Docker CLI reaches it there. Add the step to the
project's `chaos.yml`, between "Check the baseline gate" and "Run the experiment". The template
doesn't have it, because it differs for every application.

This shape passed on `ubuntu-latest` with a public demo shop (see the matrix):

```yaml
      - name: Start the application under test
        run: |
          docker compose -p app up -d
          wait_for() { timeout 900 bash -c "until curl -sf -o /dev/null '$1'; do sleep 5; done"; }
          wait_for http://localhost:4200
          # Seed or migrate here, with docker compose -p app exec -T <service> <command>.

      - name: Show the containers when the start failed
        if: failure()
        run: docker compose -p app ps -a && docker compose -p app logs --tail 20
```

- Set `BASE_URL` to the runner's address, such as `http://localhost:4200`, and `CHAOS_CONTAINER` to
  the name compose gives the container (`<project>-<service>-1`).
- Wait for what the tests need, not just for the containers to start. Put a `timeout` on every wait.
- An image built only for arm64 doesn't run on an amd64 runner. Compose only warns, and the wait
  then times out. Docker Desktop emulates arm64, so it works locally. Add
  `docker/setup-qemu-action@v4` with `platforms: arm64` before the start step. It is a third-party
  action, so ask the user first.
- A dump of container logs can hold secrets, and `secret-scan` doesn't read the job log. Leave it
  out when the environment logs credentials.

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
