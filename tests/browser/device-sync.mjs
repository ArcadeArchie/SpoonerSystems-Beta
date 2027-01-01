import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

function store() {
    const data = new Map();
    return {
        get length() { return data.size; },
        key: i => [...data.keys()][i],
        getItem: key => data.get(key) ?? null,
        setItem: (key, value) => data.set(key, String(value)),
        removeItem: key => data.delete(key)
    };
}

const storage = store(), events = new EventTarget();
const set = (key, value) => storage.setItem(key, JSON.stringify(value));
const get = key => JSON.parse(storage.getItem(key));
const layout = "psa.layout.flight.screen";
const favs = "psa.flight.ctrlFavs";
set(layout, ["local"]);
set("psa.cfg", {lang:"en", zoom:1});
set("psa.deck", {favs:{emotes:["wave"]}, local:true});
set(favs, ["lights"]);
const state = {
    v:1, page:"flight", desktop:{key:"Flight.Screen"}, cfg:{lang:"fr"},
    k:{[favs]:'["vtol"]', "psa.deck":'["salute"]'}
};
let reloads = 0, tick;
const sent = [];
const context = {
    localStorage:storage, sessionStorage:store(), window:{}, Event, console,
    addEventListener: events.addEventListener.bind(events),
    dispatchEvent: events.dispatchEvent.bind(events),
    setInterval: fn => { tick = fn; },
    location: {reload() { reloads++; }},
    XMLHttpRequest: class {
        open(method, path) { assert.equal(method, "GET"); assert.equal(path, "/api/look"); }
        send() { this.status = 200; this.responseText = JSON.stringify(state); }
    },
    fetch: async (path, options) => {
        assert.equal(path, "/api/look");
        sent.push(JSON.parse(options.body));
        return {json:async () => ({ok:true,n:1})};
    }
};
vm.runInNewContext(readFileSync(new URL("../../app/js/samepc.js", import.meta.url), "utf8"), context);
const sync = context.window.__same;
assert.equal(sync.desktop.key, "Flight.Screen");
assert.deepEqual(get(layout), ["local"]);
assert.deepEqual(get(favs), ["vtol"]);
assert.deepEqual(get("psa.deck"), {favs:{emotes:["salute"]}, local:true});
assert.deepEqual(get("psa.cfg"), {lang:"fr",zoom:1});
sync.feed(1, false);
events.dispatchEvent(new Event("input"));
set(favs, ["vtol","lights"]);
set(layout, ["new"]);
set("psa.cfg", {lang:"fr", zoom:3});
tick(); tick();
assert.equal(sent.length, 0);
sync.feed(1, true);
tick(); tick();
assert.equal(sent.length, 1);
assert.deepEqual(sent[0].ch.map(edit => edit.k), [favs]);
assert.deepEqual(sent[0].ch[0].p[0][2], ["lights"]);
sync.set(false);
assert.equal(reloads, 1);
assert.deepEqual(get(favs), ["lights"]);
assert.deepEqual(get("psa.cfg"), {lang:"en",zoom:3});
assert.deepEqual(get("psa.deck"), {favs:{emotes:["wave"]}, local:true});
assert.deepEqual(get(layout), ["new"]);
console.log("Device sync passed");
