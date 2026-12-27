// Run with Node and the path to a local Equicord checkout. No Discord session or network required.
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const crypto = require("node:crypto");
const vm = require("node:vm");
const { createRequire } = require("node:module");
const root = path.resolve(process.argv[2]);
const esbuild = createRequire(path.join(root, "package.json"))("esbuild");

function load(file, context) {
    const source = fs.readFileSync(path.join(root, "src/userplugins/aiChat", file + ".ts"), "utf8");
    const { code } = esbuild.transformSync(source, { loader: "ts", format: "cjs", target: "node22" });
    const module = { exports: {} };
    vm.runInNewContext(code, { module, require, Buffer, crypto: crypto.webcrypto, setTimeout, clearTimeout, ...context });
    return module.exports;
}

const key = crypto.randomBytes(32);
const native = load("native", {
    process: { env: { LOCALAPPDATA: "fixture" } },
    require: id => id === "node:fs/promises" ? { readFile: async file => {
        assert.equal(file, path.join("fixture", "DeskShell", "discord-voice.key"));
        return key;
    } } : require(id)
});
let sock;
const sent = [];
class Socket {
    static OPEN = 1;
    readyState = 1;
    handlers = {};
    constructor(url) { assert.equal(url, "ws://127.0.0.1:47390"); sock = this; }
    addEventListener(event, handler) { this.handlers[event] = handler; }
    send(raw) { sent.push(JSON.parse(raw)); }
    close() { this.readyState = 3; this.handlers.close(); }
    receive(frame) { return this.handlers.message({ data: JSON.stringify(frame) }); }
}

let muted = false, deaf = false, local = false, friend = true, channel = "222";
const actions = [];
const listeners = new Map();
const states = { a: { userId: "1", channelId: "222" }, b: { userId: "2", channelId: "222", mute: true } };
const stores = {
    UserStore: { getCurrentUser: () => ({ id: "1" }), getUser: id => ({ id, username: "Test " + id, getAvatarURL: () => undefined }) },
    SelectedChannelStore: { getVoiceChannelId: () => channel },
    VoiceStateStore: { getVoiceStateForUser: () => states.a, getVoiceStatesForChannel: () => states },
    ChannelStore: { getChannel: () => ({ id: "222", type: 1 }) },
    MediaEngineStore: { isSelfMute: () => muted, isSelfDeaf: () => deaf, isLocalMute: () => local },
    SpeakingStore: { isSpeaking: id => id === "2" },
    RelationshipStore: { isFriend: () => friend, isBlocked: () => false },
    StreamerModeStore: { enabled: false },
    PresenceStore: { getStatus: () => "dnd" },
    UserGuildSettingsStore: { isChannelMuted: () => false },
    VoiceActions: {
        toggleSelfMute() { muted = !muted; actions.push("mic"); },
        toggleSelfDeaf() { deaf = !deaf; actions.push("deaf"); },
        toggleLocalMute(id) { assert.equal(id, "2"); local = !local; actions.push("local"); }
    },
    lodash: { throttle: fn => Object.assign(fn, { cancel() {} }) }
};
for (const store of Object.values(stores)) {
    store.addChangeListener = fn => listeners.set(store, fn);
    store.removeChangeListener = fn => { assert.equal(listeners.get(store), fn); listeners.delete(store); };
}
const plugin = load("deskshell", {
    require: id => id === "@webpack/common" ? stores : { Logger: class { warn() { throw new Error("Unexpected plugin warning"); } } },
    IS_WEB: false, WebSocket: Socket, VencordNative: { pluginHelpers: { AIChat: { verifyDeskShell: (...args) => native.verifyDeskShell({}, ...args) } } },
    document: { hasFocus: () => false }
});
const command = (action, target, value, extra = {}) => sock.receive({
    type: "voice-control", request: crypto.randomBytes(16).toString("hex"), selfId: "1", channelId: "222", target, action, value, ...extra
});
const voice = () => sent.findLast(f => f.type === "voice");
async function run() {
    plugin.startDeskShell();
    sock.handlers.open();
    await command("mic","1",true);
    await sock.receive({ type: "voice-proof", proof: "0".repeat(64) });
    assert.equal(sock.readyState, 3);
    assert.equal(actions.length, 0);
    assert.equal(voice(), undefined);
    plugin.stopDeskShell();
    plugin.startDeskShell();
    sock.handlers.open();
    const proof = crypto.createHmac("sha256", key).update(sent.at(-1).challenge).digest("hex");
    await sock.receive({ type: "voice-proof", proof });
    assert.equal(voice().selfId, "1");
    assert.equal(voice().peers[1].friend, true);
    assert.equal(voice().peers[1].muted, true);
    assert.equal(voice().peers[1].localMuted, false);
    await command("mic","1",true);
    await command("mic","1",true);
    await command("deaf","1",true);
    await command("mic","1",false);
    assert.equal(voice().peers[0].selfMuted, true);
    await command("deaf","1",false);
    await command("mic","1",false);
    await command("local","2",true);
    assert.equal(voice().peers[1].localMuted, true);
    await command("local","2",false);
    await command("local","1",true);
    await command("mic","2",true);
    await command("local","3",true);
    await command("server","2",true);
    await command("local","2",true,{ selfId:"3" });
    await command("local","2",true,{ channelId:"333" });
    assert.deepEqual(actions, ["mic","deaf","deaf","mic","local","local"]);
    assert.equal(sent.filter(f => f.type === "voice-result" && !f.ok).length, 7);
    const message = { id:"15", channel_id:"222", author:{ id:"2", username:"Test" }, content:"Test" };
    plugin.forwardMessageToDeskShell(message);
    assert.ok(sent.at(-1).author.friend && sent.at(-1).quiet);
    plugin.pushChannelReadToDeskShell("222");
    assert.equal(sent.at(-1).type, "message-read");
    stores.StreamerModeStore.enabled = true;
    plugin.forwardMessageToDeskShell(message);
    assert.equal(sent.at(-1).type, "message-read");
    friend = false;
    listeners.get(stores.RelationshipStore)();
    assert.equal(voice().peers[1].friend, false);
    channel = undefined;
    listeners.get(stores.SelectedChannelStore)();
    assert.equal(voice().channel, null);
    await command("local","2",true);
    assert.equal(actions.length, 6);
    plugin.stopDeskShell();
    assert.equal(listeners.size, 0);
    console.log("PASS AIChat pairing, voice actions, stale and duplicate requests, friend changes, notifications and teardown");
}
run().catch(err => { plugin.stopDeskShell(); console.error(err); process.exitCode = 1; });

