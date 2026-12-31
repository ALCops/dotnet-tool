'use strict';

// Stands in for almcp in AlMcpProxyShutdownTests: an MCP server that lists no tools and misbehaves on request.
//
//   node fake-almcp.cjs orphan <pid file> --port <port> ...    leaves a process behind that a kill of the tree misses
//   node fake-almcp.cjs plain --port <port> ...                no quirk of its own, but it runs until it is killed
//   node fake-almcp.cjs mute-goodbye --port <port> ...         never answers the DELETE that ends the session
//   node fake-almcp.cjs evict --port <port> ...                answers a tools/call on its first session with 404
//   node fake-almcp.cjs evict-mute-goodbye --port <port> ...   both of the above
//   node fake-almcp.cjs fail-mute-goodbye --port <port> ...    as evict-mute-goodbye, but it answers with 500
//
// It refuses the GET stream, so a client can only learn from its own request that the session is gone.

const { spawn } = require('node:child_process');
const http = require('node:http');

const mode = process.argv[2];
const port = Number(process.argv[process.argv.indexOf('--port') + 1]);
const muteGoodbye = mode === 'mute-goodbye' || mode === 'evict-mute-goodbye' || mode === 'fail-mute-goodbye';
const evictFirstSession = mode === 'evict' || mode === 'evict-mute-goodbye';
const failFirstSession = mode === 'fail-mute-goodbye';
let sessions = 0;

const server = http.createServer((request, response) => {
    if (request.method === 'DELETE') {
        if (muteGoodbye)
            console.log('ignoring the goodbye');
        else
            response.writeHead(200).end();
        return;
    }

    if (request.method !== 'POST') {
        response.writeHead(405).end();
        return;
    }

    let body = '';
    request.on('data', (chunk) => body += chunk);
    request.on('end', () => {
        // The proxy's readiness poll is an empty POST.
        if (body === '') {
            response.writeHead(400).end();
            return;
        }

        const { id, method, params } = JSON.parse(body);
        if (id === undefined) {
            response.writeHead(202).end();
            return;
        }

        // The MCP client asks this first. almcp does not know that method and answers 400, after which the
        // client falls back to initialize.
        if (method === 'server/discover') {
            response.writeHead(400).end();
            return;
        }

        let session = request.headers['mcp-session-id'];
        let result;
        if (method === 'initialize') {
            session = `fake-${++sessions}`;
            result = { protocolVersion: params.protocolVersion, capabilities: { tools: {} }, serverInfo: { name: 'fake-almcp', version: '1.0' } };
        } else if (method === 'tools/call') {
            if (evictFirstSession && session === 'fake-1') {
                response.writeHead(404).end();
                return;
            }

            if (failFirstSession && session === 'fake-1') {
                response.writeHead(500).end();
                return;
            }

            result = { content: [{ type: 'text', text: `called on ${session}` }] };
        } else {
            result = { tools: [] };
        }

        response.writeHead(200, { 'Content-Type': 'application/json', 'Mcp-Session-Id': session });
        response.end(JSON.stringify({ jsonrpc: '2.0', id, result }));
    });
});

const listen = () => server.listen(port, '127.0.0.1');

if (mode === 'orphan') {
    // Two generations: the one in the middle ends at once, so nothing links the last one to this process
    // any more. The last one has this process's stdout and stderr, and keeps them open. It ends by itself
    // after some minutes, so a crashed test run doesn't leave it behind for good.
    const middle = `
        const orphan = require('node:child_process').spawn(process.execPath, ['-e', 'setTimeout(() => {}, 300000)'],
            { detached: true, windowsHide: true, stdio: ['ignore', 'inherit', 'inherit'] });
        require('node:fs').writeFileSync(process.argv[1], String(orphan.pid));
        orphan.unref();`;
    spawn(process.execPath, ['-e', middle, process.argv[3]], { windowsHide: true, stdio: ['ignore', 'inherit', 'inherit'] })
        .on('exit', listen);
} else {
    listen();
}
