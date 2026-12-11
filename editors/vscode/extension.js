// A small Language Server Protocol client for `chi lsp`, with no dependencies beyond VS Code.
// It keeps the server in sync with open Chimera files and maps its answers to VS Code features.
'use strict';

const vscode = require('vscode');
const { spawn } = require('child_process');
const fs = require('fs');
const os = require('os');
const path = require('path');

// The configured command, or else chi as scripts/install.ps1 installs it, or else `chi` on PATH.
function serverCommand() {
  const configured = vscode.workspace.getConfiguration('chimera').inspect('server.command');
  const chosen = configured && (configured.workspaceFolderValue || configured.workspaceValue || configured.globalValue);
  if (chosen && chosen.length > 0) { return chosen; }
  const installed = path.join(os.homedir(), '.chimera', 'bin', process.platform === 'win32' ? 'chi.exe' : 'chi');
  return fs.existsSync(installed) ? [installed, 'lsp'] : ['chi', 'lsp'];
}

class Connection {
  constructor(command, args, cwd, onNotification, onExit) {
    this.process = spawn(command, args, { cwd, stdio: ['pipe', 'pipe', 'pipe'] });
    this.nextId = 0;
    this.pending = new Map();
    this.buffer = Buffer.alloc(0);
    this.onNotification = onNotification;
    this.process.stdout.on('data', (chunk) => this.receive(chunk));
    this.process.stderr.on('data', (chunk) => console.error(`chi lsp: ${chunk}`));
    this.process.on('error', (error) => onExit(error));
    this.process.on('exit', (code) => {
      for (const { reject } of this.pending.values()) { reject(new Error('the Chimera language server stopped')); }
      this.pending.clear();
      onExit(code === 0 ? null : new Error(`the Chimera language server exited with code ${code}`));
    });
  }

  send(message) {
    const body = Buffer.from(JSON.stringify({ jsonrpc: '2.0', ...message }), 'utf8');
    this.process.stdin.write(`Content-Length: ${body.length}\r\n\r\n`);
    this.process.stdin.write(body);
  }

  request(method, params) {
    const id = ++this.nextId;
    return new Promise((resolve, reject) => {
      this.pending.set(id, { resolve, reject });
      this.send({ id, method, params });
    });
  }

  notify(method, params) { this.send({ method, params }); }

  receive(chunk) {
    this.buffer = Buffer.concat([this.buffer, chunk]);
    while (true) {
      const headerEnd = this.buffer.indexOf('\r\n\r\n');
      if (headerEnd < 0) { return; }
      const match = /Content-Length:\s*(\d+)/i.exec(this.buffer.subarray(0, headerEnd).toString('ascii'));
      const length = match ? Number(match[1]) : 0;
      if (this.buffer.length < headerEnd + 4 + length) { return; }
      const message = JSON.parse(this.buffer.subarray(headerEnd + 4, headerEnd + 4 + length).toString('utf8'));
      this.buffer = this.buffer.subarray(headerEnd + 4 + length);
      if (message.id !== undefined && this.pending.has(message.id)) {
        const { resolve, reject } = this.pending.get(message.id);
        this.pending.delete(message.id);
        if (message.error) { reject(new Error(message.error.message)); } else { resolve(message.result); }
      } else if (message.method) {
        this.onNotification(message.method, message.params);
      }
    }
  }
}

const toPosition = (position) => new vscode.Position(position.line, position.character);
const toRange = (range) => new vscode.Range(toPosition(range.start), toPosition(range.end));
const at = (document, position) => ({ textDocument: { uri: document.uri.toString() }, position: { line: position.line, character: position.character } });
const markdown = (text) => new vscode.MarkdownString(text);

function toSymbol(symbol) {
  const result = new vscode.DocumentSymbol(symbol.name, symbol.detail || '', Math.max(0, symbol.kind - 1), toRange(symbol.range), toRange(symbol.selectionRange));
  result.children = (symbol.children || []).map(toSymbol);
  return result;
}

let connection;

async function activate(context) {
  const [command, ...args] = serverCommand();
  const folder = vscode.workspace.workspaceFolders && vscode.workspace.workspaceFolders[0];
  const diagnostics = vscode.languages.createDiagnosticCollection('chimera');
  context.subscriptions.push(diagnostics);
  connection = new Connection(command, args, folder ? folder.uri.fsPath : undefined, (method, params) => {
    if (method !== 'textDocument/publishDiagnostics') { return; }
    diagnostics.set(vscode.Uri.parse(params.uri), params.diagnostics.map((item) => {
      const diagnostic = new vscode.Diagnostic(toRange(item.range), item.message, Math.max(0, (item.severity || 1) - 1));
      diagnostic.code = item.code;
      diagnostic.source = item.source;
      return diagnostic;
    }));
  }, (error) => {
    if (error) { vscode.window.showErrorMessage(`Chimera: ${error.message}. Set chimera.server.command to the command that runs \`chi lsp\`.`); }
  });

  await connection.request('initialize', {
    processId: process.pid,
    rootUri: folder ? folder.uri.toString() : null,
    capabilities: {}
  });
  connection.notify('initialized', {});

  const chimera = (document) => document.languageId === 'chimera' && document.uri.scheme === 'file';
  const open = (document) => {
    if (!chimera(document)) { return; }
    connection.notify('textDocument/didOpen', {
      textDocument: { uri: document.uri.toString(), languageId: 'chimera', version: document.version, text: document.getText() }
    });
  };
  vscode.workspace.textDocuments.forEach(open);
  context.subscriptions.push(
    vscode.workspace.onDidOpenTextDocument(open),
    vscode.workspace.onDidChangeTextDocument((event) => {
      if (!chimera(event.document)) { return; }
      connection.notify('textDocument/didChange', {
        textDocument: { uri: event.document.uri.toString(), version: event.document.version },
        contentChanges: [{ text: event.document.getText() }]
      });
    }),
    vscode.workspace.onDidCloseTextDocument((document) => {
      if (chimera(document)) { connection.notify('textDocument/didClose', { textDocument: { uri: document.uri.toString() } }); }
    })
  );

  const selector = { language: 'chimera', scheme: 'file' };
  context.subscriptions.push(
    vscode.languages.registerHoverProvider(selector, {
      async provideHover(document, position) {
        const hover = await connection.request('textDocument/hover', at(document, position));
        return hover ? new vscode.Hover(markdown(hover.contents.value), hover.range ? toRange(hover.range) : undefined) : undefined;
      }
    }),
    vscode.languages.registerDefinitionProvider(selector, {
      async provideDefinition(document, position) {
        const location = await connection.request('textDocument/definition', at(document, position));
        return location ? new vscode.Location(vscode.Uri.parse(location.uri), toRange(location.range)) : undefined;
      }
    }),
    vscode.languages.registerCompletionItemProvider(selector, {
      async provideCompletionItems(document, position) {
        const list = await connection.request('textDocument/completion', at(document, position));
        return (list ? list.items : []).map((entry) => {
          const item = new vscode.CompletionItem(entry.label, Math.max(0, entry.kind - 1));
          item.detail = entry.detail;
          if (entry.documentation) { item.documentation = markdown(entry.documentation.value); }
          return item;
        });
      }
    }, '.'),
    vscode.languages.registerDocumentFormattingEditProvider(selector, {
      async provideDocumentFormattingEdits(document) {
        const edits = await connection.request('textDocument/formatting', { textDocument: { uri: document.uri.toString() }, options: {} });
        return (edits || []).map((edit) => vscode.TextEdit.replace(toRange(edit.range), edit.newText));
      }
    }),
    vscode.languages.registerDocumentSymbolProvider(selector, {
      async provideDocumentSymbols(document) {
        const symbols = await connection.request('textDocument/documentSymbol', { textDocument: { uri: document.uri.toString() } });
        return (symbols || []).map(toSymbol);
      }
    })
  );
}

async function deactivate() {
  if (!connection) { return; }
  try {
    await connection.request('shutdown');
    connection.notify('exit');
  } catch {
    connection.process.kill();
  }
}

module.exports = { activate, deactivate };
