const vscode = require('vscode');
const fs = require('node:fs/promises');
const path = require('node:path');
const { homedir } = require('node:os');
const { parse } = require('yaml');

function activate(context) {
    context.subscriptions.push(vscode.languages.registerDefinitionProvider(
        { language: 'mcl', scheme: 'file' }, { provideDefinition }
    ));
}

async function provideDefinition(document, position, cancellation) {
    if (cancellation.isCancellationRequested) return;
    const name = expertAt(document.getText(), document.offsetAt(position));
    if (!name) return;

    try {
        const file = await findExpert(path.dirname(document.uri.fsPath), name, cancellation);
        if (file && !cancellation.isCancellationRequested) {
            return new vscode.Location(vscode.Uri.file(file), new vscode.Position(0, 0));
        }
    } catch {
        return undefined;
    }
}

function expertAt(text, offset) {
    // Preserve document offsets while hiding comments and strings, including unfinished strings.
    const source = text.replace(/\/\/[^\r\n]*|"[^"\r\n]*"?/g, value => ' '.repeat(value.length));
    const name = pipelineNameAt(source, offset);
    if (!name) return;

    for (const [, declared] of source.matchAll(/\bmission\s+([A-Z][A-Za-z0-9]*)\b/g)) {
        if (declared === name) return;
    }
    return name;
}

function pipelineNameAt(source, offset) {
    let braces = 0;
    let parentheses = 0;
    for (const { 0: token, index } of source.matchAll(/[A-Za-z0-9_]+|[{}()]/g)) {
        if (index > offset) return;
        if (token === '{') braces++;
        if (token === '}') braces = Math.max(0, braces - 1);
        if (token === '(') parentheses++;
        if (token === ')') parentheses = Math.max(0, parentheses - 1);
        if (index + token.length <= offset) continue;
        if (braces > 0 && parentheses === 0 && /^[A-Z][A-Za-z0-9]*$/.test(token)) return token;
        return;
    }
}

async function findExpert(directory, name, cancellation) {
    const local = path.join(directory, 'experts', name, 'expert.md');
    if (await isReadableFile(local)) return local;
    if (cancellation.isCancellationRequested) return;

    const recorded = await readLockPath(directory, name);
    if (!recorded || cancellation.isCancellationRequested) return;
    const file = path.resolve(directory, recorded.startsWith('~/') ? path.join(homedir(), recorded.slice(2)) : recorded);
    if (/^[\\/]{2}/.test(file) || path.basename(file) !== 'expert.md') return;
    if (await isReadableFile(file)) return file;
}

async function readLockPath(directory, name) {
    try {
        const text = await fs.readFile(path.join(directory, 'mcl.lock'), 'utf8');
        const experts = parse(text, { logLevel: 'error' })?.experts;
        if (!experts || !Object.hasOwn(experts, name)) return;
        const recorded = experts[name]?.path;
        if (typeof recorded !== 'string' || /^[\\/]{2}/.test(recorded)) return;
        if (/^[a-z][a-z0-9+.-]*:/i.test(recorded) && !path.isAbsolute(recorded)) return;
        return recorded;
    } catch {
        return undefined;
    }
}

async function isReadableFile(file) {
    const info = await fs.stat(file).catch(error => {
        if (error.code !== 'ENOENT' && error.code !== 'ENOTDIR') throw error;
        return undefined;
    });
    if (!info?.isFile()) return false;
    await fs.access(file, fs.constants.R_OK);
    return true;
}

module.exports = { activate };
