// Run with Node 22+. Use the real model and replace browser I/O with inert adapters.
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { Demo } from "./sim.js";

const source = await readFile(new URL("../../app/js/data.js", import.meta.url), "utf8");
const model = new URL("../../app/app-js/model.js", import.meta.url);
const fixture = source.replace('"/app-js/model.js"', JSON.stringify(model.href))
    .replace('import{cfg as w,onCfg as J}from"./settings.js";', 'const w={source:"demo"}, J=()=>{};')
    .replace('import{statePath as Z,ready as R,rebuild as v}from"./host.js";', 'const R=new Promise(()=>{}),v=false;')
    .replace('import{logTo as K}from"./alerts.js";', 'const K=()=>{};');
globalThis.window = { __thScene: "combat" };
globalThis.localStorage = { getItem: () => null };
globalThis.fetch = async () => ({ ok: false });
globalThis.setInterval = () => {};
const { S, tick } = await import("data:text/javascript," + encodeURIComponent(fixture));
assert.equal(new Demo().tick({ models: [] }).source, "demo");
assert.equal(S.source, "live");
assert.equal(tick().source, "none");
S.snap = { telemetry: { status: "live" }, live: { actor: { name: "Test pilot" } } };
assert.equal(tick().source, "live");
S.snap = null;
const disconnected = tick();
assert.equal(disconnected.source, "none");
assert.equal(disconnected.vehicle, null);
assert.equal(disconnected.player, null);
assert.deepEqual(disconnected.missions, []);
S.snap = { helper: { ok: true, tracked: { title: "Logged mission", objective: "Deliver cargo" } } };
const logOnly = tick();
assert.equal(logOnly.source, "none");
assert.equal(logOnly.vehicle, null);
assert.equal(logOnly.missions.length, 1);
assert.equal(logOnly.missions[0].title, "Logged mission");
