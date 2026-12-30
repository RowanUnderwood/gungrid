// Runs relay.gs with stand-ins for Google's services: node tools/share/relay.test.mjs
import { readFileSync } from 'node:fs';
import { createHash } from 'node:crypto';
import { gunzipSync, gzipSync } from 'node:zlib';
import vm from 'node:vm';
import assert from 'node:assert/strict';

const mails = [], props = {}, cache = new Map();
const blob = (data, type, name) => ({ data, type, name, getDataAsString: () => Buffer.from(data).toString('utf8') });
const world = {
  console, JSON, Date, Number, String,
  ContentService: { createTextOutput: t => t },
  Utilities: {
    newBlob: blob, base64Decode: s => Buffer.from(s, 'base64'), base64Encode: b => Buffer.from(b).toString('base64'),
    ungzip: b => blob(gunzipSync(b.data)), DigestAlgorithm: { MD5: 'md5' }, computeDigest: (a, s) => createHash(a).update(s).digest(),
  },
  LockService: { getScriptLock: () => ({ waitLock() {}, releaseLock() {} }) },
  CacheService: { getScriptCache: () => ({ get: k => cache.get(k) ?? null, put: (k, v) => cache.set(k, v) }) },
  PropertiesService: { getScriptProperties: () => ({ getProperty: k => props[k] ?? null, setProperties: p => Object.assign(props, p) }) },
  Session: { getEffectiveUser: () => ({ getEmail: () => 'owner@example.com' }) },
  MailApp: { sendEmail: m => mails.push(m) },
};
vm.createContext(world);
vm.runInContext(readFileSync(new URL('./relay.gs', import.meta.url), 'utf8'), world);
const send = body => world.doPost({ postData: { contents: typeof body === 'string' ? body : JSON.stringify(body) } });
const good = (seed = 1) => ({ format: 'gungrid-log-1', name: `2026-12-30-101112-${seed}`, summary: `# GunGrid match, seed ${seed}: Ann won\nmore`, log: gzipSync(`{"seed":${seed}}\n`).toString('base64') });

assert.equal(send(good()), 'ok');
assert.equal(mails[0].to, 'owner@example.com');
assert.equal(mails[0].subject, 'GunGrid match, seed 1: Ann won');
assert.equal(mails[0].attachments.map(a => a.name).join(), ['2026-12-30-101112-1.jsonl.gz', '2026-12-30-101112-1.md'].join());
assert.equal(send(good()), 'ok'); assert.equal(mails.length, 1); // the other player's copy
for (const bad of ['', 'x', '{}', 'null', { ...good(2), name: '../x' }, { ...good(2), summary: 'Buy now' }, { ...good(2), log: gzipSync('spam').toString('base64') }, { ...good(2), log: 'AAAA' }, 'y'.repeat(2000001)])
  assert.match(send(bad), /^(refused|error)/);
assert.equal(mails.length, 1);
for (let i = 10; i < 80; i++) send(good(i));
assert.equal(mails.length, 60); assert.equal(send(good(99)), 'full');
props.day = '2000-01-01'; assert.equal(send(good(99)), 'ok');
assert.match(world.doGet(), /running/);
console.log('RELAY TEST PASSED');
