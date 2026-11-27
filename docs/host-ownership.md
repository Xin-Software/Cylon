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
