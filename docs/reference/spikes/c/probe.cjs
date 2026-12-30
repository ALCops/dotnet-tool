// Fixture of spike c (../c-agent-launch-environment.md). Not shipped.
//
// The smallest stdio MCP server that shows what an agent gives the servers it starts: the working
// directory, PATH, the DOTNET_* variables, CLAUDE_PROJECT_DIR, the names of all variables, the executable
// and the arguments. The log also gets the client's name and version and its protocol version.
// Register it as
//   node <absolute path>/probe.cjs <label>
// It has one tool, `probe`, that returns the facts. It also appends them to a log file when it starts,
// so an agent that starts the server but never calls the tool still leaves evidence.
//
// SPIKE_C_LOG names the log file; without it the log goes to spike-c/probe.log in the temporary folder.
// The output holds personal paths: replace the home folder with ~ before you share it.
'use strict';

const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const readline = require('node:readline');

const logFile = process.env.SPIKE_C_LOG || path.join(os.tmpdir(), 'spike-c', 'probe.log');

// Windows and macOS ignore case in paths by default. path.resolve removes trailing separators.
const ignoreCase = process.platform === 'win32' || process.platform === 'darwin';
const comparable = (folder) => ignoreCase ? path.resolve(folder).toLowerCase() : path.resolve(folder);
const toolsFolder = comparable(path.join(os.homedir(), '.dotnet', 'tools'));

const facts = {
  label: process.argv[2] ?? null,
  cwd: process.cwd(),
  toolsFolderOnPath: (process.env.PATH ?? '')
    .split(path.delimiter)
    .some((entry) => comparable(entry) === toolsFolder),
  PATH: process.env.PATH ?? null,
  dotnet: Object.fromEntries(Object.entries(process.env).filter(([name]) => /^DOTNET_/i.test(name))),
  projectDir: process.env.CLAUDE_PROJECT_DIR ?? null,
  variableNames: Object.keys(process.env).sort(), // Names only: values can hold credentials.
  execPath: process.execPath,
  argv: process.argv,
};

function log(event, detail) {
  fs.mkdirSync(path.dirname(logFile), { recursive: true });
  fs.appendFileSync(logFile, JSON.stringify({ time: new Date().toISOString(), event, ...detail }) + '\n');
}

function reply(id, result) {
  process.stdout.write(JSON.stringify({ jsonrpc: '2.0', id, result }) + '\n');
}

log('start', facts);

readline.createInterface({ input: process.stdin }).on('line', (line) => {
  if (!line.trim()) return;
  const { id, method, params } = JSON.parse(line);
  if (id === undefined) return; // A notification, such as notifications/initialized.

  switch (method) {
    case 'initialize':
      log('initialize', { label: facts.label, client: params.clientInfo, protocolVersion: params.protocolVersion });
      reply(id, {
        protocolVersion: params.protocolVersion,
        capabilities: { tools: {} },
        serverInfo: { name: 'spike-c-probe', version: '1.0.0' },
      });
      break;
    case 'ping':
      reply(id, {});
      break;
    case 'tools/list':
      reply(id, {
        tools: [{
          name: 'probe',
          description: 'Returns the working directory, PATH and DOTNET_* variables this server was started with.',
          inputSchema: { type: 'object', properties: {} },
        }],
      });
      break;
    case 'tools/call':
      log('call', { label: facts.label });
      reply(id, { content: [{ type: 'text', text: JSON.stringify(facts, null, 2) }] });
      break;
    default:
      process.stdout.write(JSON.stringify({ jsonrpc: '2.0', id, error: { code: -32601, message: 'Method not found' } }) + '\n');
  }
});
