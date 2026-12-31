'use strict';

// Stands in for almcp in AlMcpProxyShutdownTests: an MCP server that lists no tools and misbehaves on request.
//
//   node fake-almcp.cjs orphan <pid file> --port <port> ...    leaves a process behind that a kill of the tree misses
//   node fake-almcp.cjs plain --port <port> ...                no quirk of its own, but it runs until it is killed
//   node fake-almcp.cjs mute-goodbye --port <port> ...         never answers the DELETE that ends the session
//   node fake-almcp.cjs evict --port <port> ...                answers a tools/call on its first session with 404
//   node fake-almcp.cjs evict-mute-goodbye --port <port> ...   both of the above
//   node fake-almcp.cjs fail-mute-goodbye --port <port> ...    as evict-mute-goodbye, but it answers with 500
//   node fake-almcp.cjs evict-then-error --port <port> ...     as evict, and al_compile gets a JSON-RPC error on the second session
//   node fake-almcp.cjs fail-one <failure> --port <port> ...   fails one call while another is pending, see answerFailOne
//
// It refuses the GET stream, so a client can only learn from its own request that the session is gone.

const { spawn } = require('node:child_process');
const http = require('node:http');

const mode = process.argv[2];
const port = Number(process.argv[process.argv.indexOf('--port') + 1]);
const muteGoodbye = mode === 'mute-goodbye' || mode === 'evict-mute-goodbye' || mode === 'fail-mute-goodbye';
const evictFirstSession = mode === 'evict' || mode === 'evict-mute-goodbye' || mode === 'evict-then-error';
const failFirstSession = mode === 'fail-mute-goodbye';
let sessions = 0;
let answerHeldCall = () => { };

function replyWithError(id, response) {
    response.writeHead(200, { 'Content-Type': 'application/json' });
    response.end(JSON.stringify({ jsonrpc: '2.0', id, error: { code: -32602, message: 'fake failure' } }));
}

// On the first session al_build gets its answer only when al_getdiagnostics is called, and al_compile fails with
// the <failure> of the command line. True when this took care of the request.
function answerFailOne(tool, id, response, answer) {
    if (tool === 'al_build') {
        answerHeldCall = answer;
        console.log('holding the call');
        return true;
    }

    if (tool === 'al_getdiagnostics')
        answerHeldCall();

    if (tool !== 'al_compile')
        return false;

    switch (process.argv[3]) {
        case 'json-rpc-error':
            replyWithError(id, response);
            break;
        case 'no-reply': // The answer ends before the reply is in it, as when the connection is lost.
            response.writeHead(200, { 'Content-Type': 'text/event-stream' }).end();
            break;
    }

    return true;
}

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

            if (mode === 'evict-then-error' && session === 'fake-2' && params.name === 'al_compile') {
                replyWithError(id, response);
                return;
            }

            result = { content: [{ type: 'text', text: `called on ${session}` }] };
            if (mode === 'fail-one' && session === 'fake-1' && answerFailOne(params.name, id, response, () => reply(session, result)))
                return;
        } else {
            result = { tools: [] };
        }

        reply(session, result);

        function reply(session, result) {
            response.writeHead(200, { 'Content-Type': 'application/json', 'Mcp-Session-Id': session });
            response.end(JSON.stringify({ jsonrpc: '2.0', id, result }));
        }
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
