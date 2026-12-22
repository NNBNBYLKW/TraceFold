#!/usr/bin/env node
'use strict';

// Original TraceFold B artwork is stored in Assets/Brand, never in this tool.
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const { spawnSync } = require('node:child_process');
const VERSION = '1.0.0';
const MASTER = 'tracefold-brand-b.svg';
const SVG_NAMES = [MASTER, ...[16, 20, 24].map(n => `tracefold-brand-b-optical-${n}.svg`)];
const ICO_SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256];
const PNG_SIZES = [...ICO_SIZES, 512, 1024];
const EXPECTED = { sharp: '0.35.5', rsvg: '2.63.2', vips: '8.18.7', png: '1.6.58', 'zlib-ng': '2.3.3' };
const sha256 = bytes => crypto.createHash('sha256').update(bytes).digest('hex').toUpperCase();
const fail = message => { throw new Error(message); };
const assert = (ok, message) => { if (!ok) fail(message); };
const canonical = p => process.platform === 'win32' ? path.resolve(p).toLowerCase() : path.resolve(p);
const samePath = (a, b) => canonical(a) === canonical(b);
function within(child, parent) {
  const relative = path.relative(canonical(parent), canonical(child));
  return relative === '' || (!relative.startsWith('..' + path.sep) && relative !== '..' && !path.isAbsolute(relative));
}
function inputPath(value) {
  assert(typeof value === 'string' && value.trim() === value && value.length > 0, 'Path must be nonempty without surrounding whitespace.');
  assert(!/[\x00-\x1f*?]/.test(value), 'Control characters and path wildcards are not allowed.');
  assert(!value.split(/[\\/]/).some(part => part === '..'), 'Parent traversal segments are not allowed.');
  if (process.platform === 'win32') {
    assert(!/^[\\/]{2}/.test(value), 'UNC and device paths are not supported.');
    assert(!/^[a-z]:[^\\/]/i.test(value), 'Drive-relative paths are not supported.');
    assert(!/^[\\/]/.test(value), 'Root-relative paths are not supported.');
    const tail = value.replace(/^[a-z]:/i, '');
    assert(!tail.includes(':') && !tail.split(/[\\/]/).some(p => /[. ]$/.test(p) && p !== '.'), 'Alternate streams and ambiguous Windows path suffixes are not allowed.');
  }
  return path.resolve(value);
}
function parseArgs(argv) {
  const result = {};
  for (let i = 0; i < argv.length; i++) {
    const flag = argv[i];
    assert(['--output', '--source', '--sharp-module', '--help', '--version'].includes(flag), `Unknown argument: ${flag}`);
    assert(!Object.hasOwn(result, flag), `Duplicate argument: ${flag}`);
    if (flag === '--help' || flag === '--version') result[flag] = true;
    else {
      assert(i + 1 < argv.length && !argv[i + 1].startsWith('--'), `Missing value: ${flag}`);
      result[flag] = inputPath(argv[++i]);
    }
  }
  if (result['--help'] || result['--version']) assert(Object.keys(result).length === 1, 'Help/version must be used alone.');
  else assert(result['--output'], '--output is required.');
  return result;
}
// lstat includes dangling links; existsSync alone would silently miss them.
function ancestors(target) {
  const found = [];
  let cursor = target;
  for (;;) {
    const stat = fs.lstatSync(cursor);
    assert(!stat.isSymbolicLink(), 'Symbolic link or junction is not allowed: ' + cursor);
    assert(samePath(fs.realpathSync.native(cursor), cursor), 'Redirected ancestor is not allowed: ' + cursor);
    found.push(cursor);
    const parent = path.dirname(cursor);
    if (parent === cursor) break;
    cursor = parent;
  }
  return found;
}
function guardPaths(targets) {
  const paths = [...new Set(targets.flatMap(ancestors))];
  if (process.platform !== 'win32') return;
  // Node has no general Windows ReparsePoint attribute API. Check all tags,
  // including those that are not exposed by lstat as symbolic links.
  const windowsRoot = process.env.SystemRoot;
  assert(windowsRoot && path.isAbsolute(windowsRoot), 'SystemRoot is required for Windows reparse-point validation.');
  const host = path.join(windowsRoot, 'System32', 'WindowsPowerShell', 'v1.0', 'powershell.exe');
  const command = "$ErrorActionPreference='Stop';try {$items=ConvertFrom-Json -InputObject ([Console]::In.ReadToEnd());foreach($item in $items){$a=[System.IO.File]::GetAttributes([string]$item);if(($a -band [System.IO.FileAttributes]::ReparsePoint) -ne 0){throw 'Reparse ancestor rejected'}};exit 0}catch{[Console]::Error.WriteLine($_.Exception.Message);exit 1}";
  const check = spawnSync(host, ['-NoLogo', '-NoProfile', '-NonInteractive', '-Command', command], {
    input: JSON.stringify(paths), encoding: 'utf8', windowsHide: true, timeout: 10000, maxBuffer: 65536
  });
  assert(!check.error && check.status === 0, 'Windows reparse-point validation failed: ' + (check.error?.message || check.stderr || 'Unknown'));
}
function validateSvg(bytes, name) {
  assert(bytes.length <= 32768, 'SVG exceeds the small-asset limit: ' + name);
  const xml = bytes.toString('utf8');
  assert(!/<!|<\?|<\s*(?:script|image|use|foreignObject|text)\b|\b(?:href|src|style|on\w+)\s*=|url\s*\(|@import|@font-face/i.test(xml), 'Active or external SVG content is not supported: ' + name);
  const tags = [...xml.matchAll(/<\s*\/?\s*([\w:-]+)/g)].map(m => m[1]);
  assert(tags.length && tags.every(tag => ['svg', 'title', 'desc', 'path', 'rect', 'circle'].includes(tag)), 'Unsupported SVG element: ' + name);
  assert(/<svg\b[^>]*\bxmlns="http:\/\/www\.w3\.org\/2000\/svg"/.test(xml), 'SVG namespace is required: ' + name);
  const size = name === MASTER ? 1024 : Number(name.match(/-(\d+)\.svg$/)[1]);
  const view = name === MASTER ? 32 : size;
  assert(xml.includes(`width="${size}"`) && xml.includes(`height="${size}"`) && xml.includes(`viewBox="0 0 ${view} ${view}"`), 'Unexpected SVG grid or intrinsic dimensions: ' + name);
}
function makeIco(frames) {
  const header = Buffer.alloc(6 + 16 * frames.length);
  header.writeUInt16LE(1, 2);
  header.writeUInt16LE(frames.length, 4);
  let offset = header.length;
  frames.forEach(({ size, bytes }, i) => {
    const entry = 6 + i * 16;
    header[entry] = header[entry + 1] = size === 256 ? 0 : size;
    header.writeUInt16LE(1, entry + 4);
    header.writeUInt16LE(32, entry + 6);
    header.writeUInt32LE(bytes.length, entry + 8);
    header.writeUInt32LE(offset, entry + 12);
    offset += bytes.length;
  });
  return Buffer.concat([header, ...frames.map(frame => frame.bytes)]);
}
async function main() {
  const args = parseArgs(process.argv.slice(2));
  if (args['--help']) {
    console.log('Usage: node render-brand-assets.cjs --output NEW_DIRECTORY [--source SVG_DIRECTORY] [--sharp-module EXISTING_SHARP_PATH]\nOutput parent must exist. Links/reparse ancestors, existing output, and output within the source directory are rejected. No install, download, overwrite, or cleanup is performed.');
    return;
  }
  if (args['--version']) { console.log(VERSION); return; }
  const source = args['--source'] || path.resolve(__dirname, '../../src/TraceFold.Media.Desktop/Assets/Brand');
  const output = args['--output'];
  const parent = path.dirname(output);
  assert(!within(output, source) && !within(source, output), 'Output and source must be separate directory trees.');
  try { fs.lstatSync(output); fail('Output already exists; choose a fresh directory.'); }
  catch (error) { if (error.code !== 'ENOENT') throw error; }
  guardPaths([source, parent, ...SVG_NAMES.map(name => path.join(source, name))]);
  assert(fs.lstatSync(source).isDirectory() && fs.lstatSync(parent).isDirectory(), 'Source and output parent must be existing directories.');
  const sources = new Map(SVG_NAMES.map(name => {
    const file = path.join(source, name);
    assert(fs.lstatSync(file).isFile(), 'Source must be a regular file: ' + name);
    const bytes = fs.readFileSync(file);
    validateSvg(bytes, name);
    return [name, bytes];
  }));
  let moduleEntry;
  try { moduleEntry = require.resolve(args['--sharp-module'] || 'sharp'); }
  catch { fail('Existing sharp is required. Supply --sharp-module or make sharp resolvable; nothing will be installed.'); }
  guardPaths([moduleEntry]);
  const sharp = require(moduleEntry);
  for (const [component, version] of Object.entries(EXPECTED)) assert(sharp.versions?.[component] === version, `Required ${component} ${version}; found ${sharp.versions?.[component] || 'Unknown'}. No output was created.`);
  assert(sharp.format.svg.input.buffer, 'The existing sharp build must support SVG buffers.');
  sharp.concurrency(1);
  sharp.cache(false);
  fs.mkdirSync(output); // Atomic, non-recursive claim; fails if another writer won.
  guardPaths([output]);
  const ownership = fs.lstatSync(output, { bigint: true });
  const parentIdentity = fs.lstatSync(parent, { bigint: true });
  const files = [];
  function writeOwned(name, bytes, details) {
    const current = fs.lstatSync(output, { bigint: true });
    const currentParent = fs.lstatSync(parent, { bigint: true });
    assert(!current.isSymbolicLink() && current.dev === ownership.dev && current.ino === ownership.ino && samePath(fs.realpathSync.native(output), output), 'Output ownership changed; refusing further writes.');
    assert(currentParent.dev === parentIdentity.dev && currentParent.ino === parentIdentity.ino, 'Output parent changed; refusing further writes.');
    assert(path.basename(name) === name, 'Output filename must be a leaf.');
    fs.writeFileSync(path.join(output, name), bytes, { flag: 'wx' });
    assert(fs.readFileSync(path.join(output, name)).equals(Buffer.from(bytes)), 'Output readback differs: ' + name);
    files.push({ file: name, bytes: Buffer.byteLength(bytes), sha256: sha256(bytes), ...details });
  }
  for (const [name, bytes] of sources) writeOwned(name, bytes, { kind: 'SVG', sourceBytesUnchanged: true });
  const pngs = new Map();
  for (const size of PNG_SIZES) {
    const svgName = size <= 24 ? `tracefold-brand-b-optical-${size}.svg` : MASTER;
    const intrinsic = size <= 24 ? size : 1024;
    // Keep the density, resize, alpha and encoder chain used for the brand assets.
    const bytes = await sharp(sources.get(svgName), { density: 72 * size / intrinsic })
      .resize(size, size).ensureAlpha().png().toBuffer();
    const decoded = await sharp(bytes).raw().toBuffer({ resolveWithObject: true });
    assert(decoded.info.width === size && decoded.info.height === size && decoded.info.channels === 4, 'Unexpected PNG dimensions or channels.');
    assert(bytes.readUInt32BE(16) === size && bytes.readUInt32BE(20) === size && bytes[24] === 8 && bytes[25] === 6, 'Expected 8-bit RGBA PNG.');
    let min = 255, max = 0;
    for (let i = 3; i < decoded.data.length; i += 4) { min = Math.min(min, decoded.data[i]); max = Math.max(max, decoded.data[i]); }
    assert(min === 0 && max === 255, 'PNG must contain transparent background and opaque artwork.');
    writeOwned(`tracefold-brand-b-${size}.png`, bytes, { kind: 'PNG', width: size, height: size, sourceSVG: svgName, alpha: { min, max }, decode: 'Passed' });
    pngs.set(size, bytes);
  }
  const ico = makeIco(ICO_SIZES.map(size => ({ size, bytes: pngs.get(size) })));
  assert(ico.readUInt16LE(0) === 0 && ico.readUInt16LE(2) === 1 && ico.readUInt16LE(4) === ICO_SIZES.length, 'Invalid ICO header.');
  let next = 6 + 16 * ICO_SIZES.length;
  const frames = [];
  for (let i = 0; i < ICO_SIZES.length; i++) {
    const entry = 6 + 16 * i, size = ICO_SIZES[i];
    const offset = ico.readUInt32LE(entry + 12), length = ico.readUInt32LE(entry + 8);
    assert((ico[entry] || 256) === size && (ico[entry + 1] || 256) === size && ico[entry + 2] === 0 && ico[entry + 3] === 0, 'Invalid ICO directory dimensions or reserved fields.');
    assert(ico.readUInt16LE(entry + 4) === 1 && ico.readUInt16LE(entry + 6) === 32, 'Invalid ICO planes/depth.');
    assert(offset === next && offset + length <= ico.length, 'Invalid ICO offset or bounds.');
    const bytes = ico.subarray(offset, offset + length);
    assert(bytes.equals(pngs.get(size)), 'ICO payload does not match its standalone PNG.');
    const decoded = await sharp(bytes).raw().toBuffer({ resolveWithObject: true });
    assert(decoded.info.width === size && decoded.info.height === size && decoded.info.channels === 4, 'ICO payload decode failed.');
    frames.push({ size, offset, bytes: length, encoding: 'PNG RGBA', sha256: sha256(bytes), decode: 'Passed' });
    next += length;
  }
  assert(next === ico.length, 'Unexpected ICO trailing bytes.');
  writeOwned('tracefold-brand-b.ico', ico, { kind: 'ICO', frames: ICO_SIZES.length });
  guardPaths([source, output, ...SVG_NAMES.map(name => path.join(source, name))]);
  for (const [name, bytes] of sources) assert(fs.readFileSync(path.join(source, name)).equals(bytes), 'SVG source changed during rendering: ' + name);
  const manifest = {
    schemaVersion: 1, generator: { name: 'render-brand-assets', version: VERSION, sha256: sha256(fs.readFileSync(__filename)) },
    runtime: { node: process.version, platform: process.platform, architecture: process.arch, sharp: sharp.versions },
    parameters: { source: 'Four named SVG masters', output: 'Explicit fresh directory', pngSizes: PNG_SIZES, icoSizes: ICO_SIZES, concurrency: 1, cache: false },
    sourceSVGs: [...sources].map(([file, bytes]) => ({ file, bytes: bytes.length, sha256: sha256(bytes), sourceBytesUnchanged: true })),
    files, frames,
    validation: { rendered: 'Passed', pngDecodeAndAlpha: 'Passed', icoDirectoryAndPayloadDecode: 'Passed', outputReadback: 'Passed', sourceBytesUnchanged: true, visualAcceptance: 'NotRun', realWindowsDisplay: 'NotRun' }
  };
  writeOwned('render-manifest.json', JSON.stringify(manifest, null, 2) + '\n', { kind: 'Manifest' });
  console.log(JSON.stringify({ generatorVersion: VERSION, assetFiles: 16, pngFiles: 11, icoFrames: 9, rendered: 'Passed', visualAcceptance: 'NotRun' }));
}
main().catch(error => { console.error('Brand rendering failed: ' + error.message); process.exitCode = 1; });
