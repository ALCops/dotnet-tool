// Spike b fixture (docs/reference/spikes/b-edit-host-transport.md), not shipped and not the edit host
// protocol: a throwaway JSON-RPC 2.0 server, one message per line, started by EditHostTransportSpikeTests.
//
//   node edit-host.cjs <pipe or socket path>
//
// It passes the endpoint to net.Server.listen as it is, and prints one JSON line when it listens or fails to.
'use strict';

const net = require('net');

const endpoint = process.argv[2];
const print = (outcome) => process.stdout.write(JSON.stringify({ ...outcome, node: process.version }) + '\n');

const server = net.createServer((connection) => {
    const send = (message, sent) => connection.write(JSON.stringify({ jsonrpc: '2.0', ...message }) + '\n', sent);

    // setEncoding, so that a character split over two chunks stays whole.
    connection.setEncoding('utf8');
    let pending = '';
    connection.on('data', (chunk) => {
        const lines = (pending + chunk).split('\n');
        pending = lines.pop();
        for (const line of lines) {
            handle(JSON.parse(line), send);
        }
    });
    // The client going away is not an error of the server.
    connection.on('error', () => connection.destroy());
});

function handle({ id, method, params }, send) {
    switch (method) {
        case 'handshake':
            send({ id, result: { protocolVersion: params.protocolVersion, token: process.env.ALCOPS_SPIKE_TOKEN ?? null } });
            break;
        case 'echo':
            send({ id, result: params });
            break;
        // Read, but never answered. The notification tells the client that it was read.
        case 'silence':
            send({ method: 'silent' });
            break;
        // Hangs the whole process, so what the client sends next stays unread. connection.pause() is not
        // enough: Node then still reads from the socket, into its own buffer. The minute is the limit for
        // a test run that crashed, as the stdin handler below can't run either.
        case 'stall':
            send({ method: 'stalled' }, () => {
                Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, 60_000);
                process.exit(3);
            });
            break;
        // Ends in order: no new connections, and the process ends when the client is gone.
        case 'close':
            server.close();
            process.stdin.destroy();
            break;
        // Ends at once, as an extension host that is shut down does.
        case 'exit':
            process.exit(0);
            break;
        default:
            send({ id, error: { code: -32601, message: `Method not found: ${method}` } });
    }
}

server.on('error', (error) => {
    print({ event: 'error', code: error.code, message: error.message });
    process.exitCode = 1;
    process.stdin.destroy();
});
server.listen(endpoint, () => print({ event: 'listening', address: server.address() }));

// The test holds the other end of stdin, so this server doesn't outlive a test run that crashed.
process.stdin.on('end', () => process.exit(2));
process.stdin.resume();
