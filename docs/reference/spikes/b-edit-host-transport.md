# Spike b. Edit host transport

Measures the transport of [D14](../../adr/0014-changes-go-through-writers-disk-dry-run-and-edit-host.md) on the three operating systems of [D7](../../adr/0007-windows-linux-and-macos-are-first-class-platforms.md). Run on 2026-12-30, issue #32.

## Question

Does a .NET client talk to a Node server over a Windows named pipe and a Unix socket, with newline-delimited JSON-RPC 2.0, on Windows, Linux and macOS? What fails at the macOS socket path limit, and what does .NET do with a bare pipe name compared with a full path?

## Answer

Yes, on all three, with the standard library on both sides.

- **The path limit is 103 bytes on macOS and 107 on Linux**, one less than `sun_path`. .NET refuses a longer path before it connects. Node accepts longer paths than .NET does, on macOS up to 253 bytes, so the server can listen where no .NET client can connect: the extension has to check the length itself.
- **A bare name isn't always in `/tmp`.** On Linux and macOS, .NET puts it in the temporary folder, which is `TMPDIR` when that's set, as on macOS. Node takes a bare name as a file in its working directory. A full path means the same to both.
- **A crashed server leaves its socket file**, which blocks the next server on the same path. On Windows the pipe ends with its server.
- **A host that is gone doesn't always give an exception.** A client that waits for a reply usually reads 0 bytes. All forms are listed below, and they all mean `Unavailable`.

D14 stands. What it leaves to WP09 is under [For WP09](#for-wp09).

## Method

The tests are in `tests/ALCops.Mcp.Tests/Spikes/EditHostTransportSpikeTests.cs` (`dotnet test --filter "Spike=b"`). Each one starts `EditHost/edit-host.cjs`, a throwaway Node server, on an endpoint of its own, and connects to it from .NET.

- **The server** passes its argument to `net.Server.listen` as it is, reads one JSON-RPC message per line, and prints whether it listens or why not.
- **The client** is `NamedPipeClientStream` on Windows and `Socket` with `UnixDomainSocketEndPoint` elsewhere. On Linux and macOS, the large message, the handshake and the tests with a server that is gone run over both classes.
- **A crash** is `Process.Kill`: SIGKILL on Linux and macOS, `TerminateProcess` on Windows.
- **The token** is set on the `ProcessStartInfo` of the server, which sends it back in the handshake.

Every test writes what it measured to its output, which the `.trx` files of the CI runs keep. Without `node` on PATH, all tests are skipped.

## Versions

| | OS | Architecture | Node | .NET |
|---|---|---|---|---|
| `windows-latest` | Windows 10.0.26100 | x64 | 22.24.0 | 10.0.16 |
| `ubuntu-latest` | Ubuntu 26.04.1 | x64 | 24.24.0 | 10.0.16 |
| `macos-latest` | macOS 26.7.3 | arm64 | 24.24.0 | 10.0.16 |
| Local | Windows 11, 10.0.26200 | x64 | 26.15.1 | 10.0.16 |

The two Windows systems gave the same results.

## Observations

### Request and reply

A request gets its reply on all three systems. A message of a million characters with accents arrives complete in both directions, as raw UTF-8 and not as `\u00E9` escapes, and the next message on the connection still works. That is 1.3 MB each way, with a read already waiting while the request is written; the server replies when it has the whole line. It works over `NamedPipeClientStream` on all three, and over `Socket` on Linux and macOS. The server has to decode the stream and not each chunk (`setEncoding('utf8')` in Node), because a chunk can end inside a character. The token arrives in the handshake over the same classes, and only the child that was started with it has it.

### A bare name and a full path

| | Windows | Linux | macOS |
|---|---|---|---|
| Bare name in .NET (`NamedPipeClientStream`) | `\\.\pipe\<name>` | `/tmp/CoreFxPipe_<name>`, `TMPDIR` not set | `/var/folders/<..>/T/CoreFxPipe_<name>`, from `TMPDIR` |
| Bare name in Node | `EACCES` when it listens | A file in the working directory | As Linux |
| Full path in Node | Works, as `\\.\pipe\<name>` | Works | Works |
| Full path in `NamedPipeClientStream` | `TimeoutException`: only the bare name works | Works | Works |

### A socket path that is too long

| | Linux | macOS |
|---|---|---|
| `sun_path` | 108 bytes | 104 bytes |
| Longest path in .NET | 107 bytes | 103 bytes |
| Longest path in Node | 108 bytes, then `EINVAL` when it listens | 253 bytes, then `EINVAL` when it listens |

One byte more in .NET gives this, from `UnixDomainSocketEndPoint` and from `NamedPipeClientStream.ConnectAsync`:

```
System.ArgumentOutOfRangeException: The path '<path>' is of an invalid length for use with domain sockets
on this platform.  The length must be between 1 and 104 characters, inclusive. (Parameter 'path')
```

On Linux it says 108. The message is wrong twice: the limit is one less than it says, and it counts UTF-8 bytes, not characters.

So on macOS, Node listens on a path of 104 to 253 bytes, the socket file is there under its full name, and .NET can't connect to it.

The temporary folder of the macOS runner is 49 bytes long, so 54 remain for the file name.

### The socket file of a server that is gone

| Linux and macOS | Result |
|---|---|
| Server killed, or ended with `process.exit` | The file stays |
| Server ended with `server.close()` | Node removes the file |
| `Socket` connects to the file that stayed | `SocketException` (`ConnectionRefused`): "Connection refused" |
| `NamedPipeClientStream` connects to the file that stayed | `TimeoutException`, when its time-out ends (500 ms in the test) |
| A new server listens on it | `EADDRINUSE`, until someone deletes the file |

On all three systems, `EADDRINUSE` is also what a second server gets while the first one runs. Only a connect tells the two apart, and `NamedPipeClientStream` needs its whole time-out for it: it keeps trying when the connection is refused, as it does when there is no file. On Windows, a new server can listen on the pipe of a killed one.

### A server that is gone

| Moment | Windows | Linux | macOS |
|---|---|---|---|
| Killed while the client waits for the reply | 0 bytes read | 0 bytes read | 0 bytes read |
| Killed with a request it hadn't read | 0 bytes read | `IOException` | 0 bytes read |
| The next write | `IOException` | `IOException` | `IOException` |
| Connect with `Socket`, no socket file | | `SocketException` (`AddressNotAvailable`) | As Linux |
| Connect with `NamedPipeClientStream`, no server | `TimeoutException` | `TimeoutException` | `TimeoutException` |

`NamedPipeClientStream` keeps trying until its time-out. Without one it waits until it's cancelled.

The messages:

| Exception | Message |
|---|---|
| `IOException` on the write, Windows | "Pipe is broken." |
| `IOException` on the write, Linux and macOS | `Socket`: "Unable to write data to the transport connection: Broken pipe." `NamedPipeClientStream`: "Broken pipe". Inside: `SocketException` (`Shutdown`), "Broken pipe" |
| `IOException` on the read, Linux | `Socket`: "Unable to read data from the transport connection: Connection reset by peer." `NamedPipeClientStream`: "Connection reset by peer". Inside: `SocketException` (`ConnectionReset`), "Connection reset by peer" |
| `SocketException` on the connect, no socket file | Linux: "Cannot assign requested address". macOS: "Can't assign requested address". .NET doesn't say that the file is missing |
| `TimeoutException` | "The operation has timed out." |

## For WP09

- **The extension chooses the endpoint**: `\\.\pipe\<name>` on Windows, and a full path in `os.tmpdir()` elsewhere. The name is short and new for each session, for example `alcops-<8 hex digits>.sock`, so a file that stayed never blocks the next session.
- **The extension checks the length before it listens**: at most 103 bytes of UTF-8 on macOS and 107 on Linux. `listen` succeeding proves nothing. When `os.tmpdir()` is too long, `/tmp` is the way out.
- **The extension calls `server.close()` when it's deactivated**, which removes the file. After a crash the file stays in the temporary folder and does no harm.
- **The tool removes the `\\.\pipe\` prefix on Windows** before it connects, or the protocol says that the bare name is passed. The specification has to choose one.
- **One client class is enough**: `NamedPipeClientStream` takes a full path on Linux and macOS, and it carried the handshake and the 1.3 MB message there as `Socket` did. The consequence is that a time-out is the only signal for the socket file of a crashed host, the same as for a missing one. `Socket` would say `ConnectionRefused`, but both cases mean `Unavailable`, so the tool doesn't need the difference.
- **The tool sets a time-out on the connect.** An endpoint without a server, or with the socket file of a crashed one, otherwise makes the call wait forever.
- **`Unavailable` covers** 0 bytes read before the reply is complete, `IOException`, `SocketException`, and `TimeoutException` on the connect. A path that is too long (`ArgumentOutOfRangeException`) is a mistake in the launch line, not a host that is gone.
- **`Unavailable` after the request was sent doesn't mean that nothing was written.** The host can apply the edits and disappear before it replies. The message has to say so, and the tool must not send the request again by itself.

Not covered: a real VS Code extension host, the direction in which the token travels there (the extension starts the tool, while here the client starts the server; both are an environment variable of a child process), access by other users of the machine, and Windows and Linux on arm64.
