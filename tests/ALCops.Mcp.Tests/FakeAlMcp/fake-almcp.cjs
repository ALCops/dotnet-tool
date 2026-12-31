'use strict';

// Stands in for almcp in AlMcpProxyShutdownTests: an MCP server without tools that is hard to stop.
//
//   node fake-almcp.cjs orphan <pid file> --port <port> ...    leaves a process behind that a kill of the tree misses
//   node fake-almcp.cjs plain --port <port> ...                no quirk of its own, but it runs until it is killed
//   node fake-almcp.cjs mute-goodbye --port <port> ...         never answers the DELETE that ends the session

const { spawn } = require('node:child_process');
const http = require('node:http');

const mode = process.argv[2];
const port = Number(process.argv[process.argv.indexOf('--port') + 1]);

const server = http.createServer((request, response) => {
    if (request.method === 'DELETE') {
        if (mode !== 'mute-goodbye')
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

        const result = method === 'initialize'
            ? { protocolVersion: params.protocolVersion, capabilities: { tools: {} }, serverInfo: { name: 'fake-almcp', version: '1.0' } }
            : { tools: [] };
        response.writeHead(200, { 'Content-Type': 'application/json', 'Mcp-Session-Id': 'fake' });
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
