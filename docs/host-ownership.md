# Host troubleshooting

Cylon runs one host for your user account. Use these commands outside a Git checkout to check or control it:

```sh
cylon status
cylon start
cylon stop
```

`cylon status` reports whether the host and API are ready. It also reports telemetry service errors.

## Restart the API

Run `cylon service restart api` to restart the API. Run `cylon service stop api` to stop it.

Cylon normally serves the local API at `http://127.0.0.1:5280`. Set `CYLON_API_PORT` before starting the host to select another port.

## Change the data directory

Set `CYLON_HOME` before starting the host to select another data directory. Stop the host before changing this setting.

## Recover from a failed start

Run `cylon status` again after a short wait. The host retries an API recovery after an unexpected exit.

If the API still does not start, check the reported error. A port conflict means another process uses the selected port. Stop that process or choose another port.
