# Host ownership

The host must hold `HostOwnership` for its lifetime.
All host candidates for a user must use the same directory.
The default directory is `.cylon` in the user's home directory.
The lifecycle must resolve configuration consistently before it selects this directory.

Discovery returns an identity hint, not proof that a host is ready.
A process can exit or replace its record during discovery.
The lifecycle must verify the identity through a host handshake before it uses an endpoint.
It must retry discovery when the handshake fails.
The lifecycle must never delete the lock file while another process can use it.
An unlocked identity record is stale and does not establish ownership.
A held lock without a published identity means the host is unavailable or still starting.
Stop retries discovery while the lock remains held and startup has not finished.

The CLI uses `CYLON_HOME` to select the host data directory when it is set.
Otherwise, it uses the default directory.
The host removes any previous endpoint under the ownership lock before it publishes its identity.
The host listens on loopback and publishes its port in `host-endpoint`.
On Unix, the host creates the identity file with read and write permissions for the owner only.
Clients send the discovered identity with each request and verify the returned identity.
The host allows one second to read a request and send its response.
The endpoint and process ID files are hints and can remain after a process exits.
The ownership lock determines whether those hints can identify a running host.
Start and stop wait at most ten seconds for the host to become ready or release ownership.
Service startup and supervision are separate work.
