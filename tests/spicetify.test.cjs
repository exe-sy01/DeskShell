const test = require("node:test");
const assert = require("node:assert/strict");
const vm = require("node:vm");
const fs = require("node:fs");
const { createHmac, randomBytes, webcrypto } = require("node:crypto");

test("only the paired shell can change playback, including a verified queue selection", async () => {
    const calls = [], messages = [];
    let client, heartbeat;
    class Socket {
        static OPEN = 1;
        readyState = 1;
        constructor() { client = this; }
        send(json) { messages.push(JSON.parse(json)); }
    }
    const player = {
        data: { item: { uri: "spotify:track:fixture", name: "Test" }, duration: 120000 },
        addEventListener() {},
        setHeart: value => calls.push(["save", value]),
        setShuffle: value => calls.push(["shuffle", value]),
        setRepeat: value => calls.push(["repeat", value]),
        seek: value => calls.push(["seek", value])
    };
    const key = randomBytes(32);
    const source = fs.readFileSync(require.resolve("../spicetify/deskshell.js"), "utf8")
        .replace("__DESKSHELL_PAIRING_KEY__", key.toString("base64"));
    const spicetify = { Player: player };
    vm.runInNewContext(source, {
        window: { crypto: webcrypto, Spicetify: spicetify, addEventListener() {} },
        crypto: webcrypto, atob, TextEncoder, WebSocket: Socket, clearTimeout, setTimeout: () => {},
        setInterval(fn) { heartbeat = fn; }, clearInterval() {}
    });
    const receive = msg => client.onmessage({ target: client, data: JSON.stringify(msg) });
    const pair = async secret => {
        client.onopen();
        const nonce = messages.at(-2).challenge;
        await receive({ proof: createHmac("sha256", secret).update(nonce).digest("base64") });
    };
    await pair(randomBytes(32));
    await receive({ action: "save", value: true });
    assert.equal(messages.at(-1).track.controlId, undefined);
    assert.equal(calls.length, 0);
    await pair(key);
    const id = messages.at(-1).track.controlId;
    assert.ok(id);
    assert.equal(messages.at(-1).track.canSave, true);
    const command = (action, value) => receive({ controlId: id, action, value });
    const requestId = "a".repeat(32);
    const request = (action, value) => receive({ controlId: id, action, value, requestId });
    const uri = "spotify:track:" + "a".repeat(22);
    const added = [];
    player.origin = { addToQueue: ([song]) => added.push(song.uri) };
    const definition = {};
    const item = { data: { uri, name: "Fixture", artists: { items: [{ profile: { name: "Test" } }] },
        albumOfTrack: { name: "Album" } } };
    spicetify.GraphQL = {
        Definitions: { searchTracks: definition },
        Request: async (def, options) => {
            assert.equal(def, definition);
            assert.equal(options.searchTerm, "Test artist");
            return { data: { searchV2: { tracksV2: { items: [
                { item }, { item }, { item: { data: { uri: "spotify:artist:fixture", name: "Artist" } } },
                { item: { data: { ...item.data, uri: "spotify:track:" + "b".repeat(22), playability: { playable: false } } } }
            ] } } } };
        }
    };
    await request("search", " Test artist ");
    const reply = messages.at(-1);
    assert.equal(reply.replyTo, requestId);
    assert.equal(reply.songs.length, 1);
    const result = reply.songs[0];
    assert.deepEqual(result, { id: result.id, title: "Fixture", artist: "Test", album: "Album" });
    assert.ok(result.id && !JSON.stringify(reply).includes("spotify:"));
    await request("enqueue", uri);
    assert.equal(messages.at(-1).ok, false);
    await request("enqueue", result.id);
    assert.equal(messages.at(-2).ok, true);
    await request("enqueue", result.id);
    assert.equal(messages.at(-1).ok, false);
    assert.deepEqual(added, [uri]);
    spicetify.GraphQL.Request = async () => { throw new Error("Unavailable"); };
    await request("search", "Test artist");
    assert.deepEqual(messages.at(-1), { replyTo: requestId, ok: false });
    const expected = [["save", true], ["save", false], ["shuffle", true], ["shuffle", false],
        ["repeat", 1], ["repeat", 2], ["repeat", 0], ["seek", 0], ["seek", 75500]];
    for (const [action, value] of expected) await command(action, value);
    for (const [action, value] of [["repeat", 3], ["save", 1], ["shuffle", "false"], ["seek", 120000],
        ["seek", -2], ["seek", 0.25], ["unknown", true]]) await command(action, value);
    const skipped = [];
    player.origin = { skipToNext: ({ uri, uid }) => skipped.push([uri, uid]) };
    const entry = (key, uid) => ({ contextTrack: {
        uri: "spotify:track:" + key, uid, metadata: { title: key, artist_name: "Artist" }
    } });
    const tracks = [entry("Same", "one"), entry("Different", "two"), entry("Same", "three"),
        entry("Other"), entry("Other"), { contextTrack: { uri: "spotify:delimiter" } }];
    spicetify.Queue = { nextTracks: tracks };
    heartbeat();
    const queue = messages.at(-1).queue;
    assert.equal(queue.length, 5);
    assert.equal(queue[2].title, "Same");
    assert.equal(queue[2].artist, "Artist");
    assert.equal(queue[4].selectable, false);
    assert.ok(!JSON.stringify(queue).includes("spotify:"));
    assert.notEqual(queue[0].id, queue[2].id);
    heartbeat();
    assert.ok(!("queue" in messages.at(-1)));
    await command("queue", queue[2].id);
    assert.deepEqual(skipped, [["spotify:track:Same", "three"]]);
    await command("queue", queue[4].id);
    await command("queue", "spotify:track:arbitrary");
    [tracks[0], tracks[2]] = [tracks[2], tracks[0]];
    await command("queue", queue[2].id);
    assert.match(messages.at(-1).queueError, /changed/);
    assert.ok(messages.at(-1).queue);
    assert.equal(skipped.length, 1);
    const edits = [];
    player.origin.reorderQueue = ([source], destination) => {
        const target = destination.before ?? destination.after;
        edits.push(["move", source.uid, target.uid, !!destination.after]);
        const [row] = tracks.splice(tracks.findIndex(t => t.contextTrack.uid === source.uid), 1);
        const i = tracks.findIndex(t => t.contextTrack.uid === target.uid);
        tracks.splice(i + (destination.after ? 1 : 0), 0, row);
    };
    player.origin.removeFromQueue = ([source]) => {
        edits.push(["remove", source.uid, source.uri]);
        tracks.splice(tracks.findIndex(t => t.contextTrack.uid === source.uid), 1);
    };
    heartbeat();
    let rows = messages.at(-1).queue;
    assert.ok(rows[0].movable && rows[2].removable);
    assert.ok(!rows[3].movable && !rows[4].removable);
    await command("remove", rows[3].id);
    await command("move", { id: rows[0].id, anchor: rows[4].id, after: true });
    await command("move", { id: rows[0].id, anchor: rows[0].id, after: false });
    await command("remove", "spotify:track:arbitrary");
    assert.equal(edits.length, 0);
    await command("move", { id: rows[0].id, anchor: rows[2].id, after: true });
    const moved = messages.at(-1).queue;
    await command("remove", rows[0].id);
    assert.equal(edits.length, 1);
    await command("move", { id: moved[2].id, anchor: moved[0].id, after: false });
    rows = messages.at(-1).queue;
    await command("remove", rows[2].id);
    assert.deepEqual(edits, [
        ["move", "three", "one", true], ["move", "three", "two", false], ["remove", "one", "spotify:track:Same"]
    ]);
    assert.equal(tracks[0].contextTrack.uid, "three");
    assert.equal(skipped.length, 1);
    const stale = messages.at(-1).queue;
    tracks.unshift(entry("New", "new"));
    await command("remove", stale[0].id);
    assert.equal(edits.length, 3);
    assert.match(messages.at(-1).queueError, /changed/);
    spicetify.Queue.nextTracks = Array.from({ length: 110 }, (_, i) => entry("Song " + i, String(i)));
    spicetify.Queue.nextTracks.push(entry("Song 0"));
    heartbeat();
    assert.equal(messages.at(-1).queue.length, 100);
    assert.equal(messages.at(-1).queue[0].removable, false);
    spicetify.Queue.nextTracks = [];
    heartbeat();
    assert.deepEqual(messages.at(-1).queue, []);
    player.data.item.uri = "spotify:track:different";
    await command("save", true);
    await command("seek", 10);
    heartbeat();
    assert.notEqual(messages.at(-1).track.controlId, id);
    player.data.item.uri = "spotify:episode:fixture";
    heartbeat();
    assert.equal(messages.at(-1).track.canSave, false);
    await receive({ controlId: messages.at(-1).track.controlId, action: "save", value: true });
    assert.deepEqual(calls, expected);
});

test("DeskShell sends only metadata, copes with a late player and reconnects", () => {
    const listeners = {}, messages = [];
    let socket, retry, heartbeat;
    class Socket {
        static OPEN = 1;
        constructor(url) {
            assert.equal(url, "ws://127.0.0.1:47391/");
            socket = this;
        }
        readyState = 1;
        send(json) { messages.push(JSON.parse(json)); }
        close() { this.onclose(); }
    }
    const window = { addEventListener(type, fn) { listeners[type] = fn; } };
    vm.runInNewContext(fs.readFileSync(require.resolve("../spicetify/deskshell.js"), "utf8"), {
        window, WebSocket: Socket,
        setInterval(fn) { heartbeat = fn; }, clearInterval() { heartbeat = null; },
        setTimeout(fn) { retry = fn; }, clearTimeout() { retry = null; }
    });
    assert.ok(!socket);
    const player = {
        addEventListener: window.addEventListener,
        data: {
            item: { metadata: { title: "Test", artist_name: "A", "artist_name:1": "B", album_title: "Album",
                "collection.in_collection": "true", unrelated: "private" } },
            duration: 200000, positionAsOfTimestamp: 10000, shuffle: true, repeat: 2, isPaused: false,
            context: { metadata: { context_description: "Playlist" } }
        }
    };
    window.Spicetify = { Player: { addEventListener: window.addEventListener } };
    retry();
    window.Spicetify.Player = player;
    window.Spicetify.Queue = { nextTracks: [{ contextTrack: { metadata: { title: "Next", artist_name: "C" } } }] };
    socket.onopen();
    assert.deepEqual(messages[0], { version: 1, track: {
        title: "Test", artist: "A, B", album: "Album", saved: true, context: "Playlist",
        durationMs: 200000, positionMs: 10000, speed: 1, next: "Next — C", shuffle: true, repeat: 2
    } });
    player.data.isPaused = true;
    listeners.onplaypause();
    assert.equal(messages.at(-1).track.speed, 0);
    delete window.Spicetify.Queue;
    player.getProgress = () => 17500;
    heartbeat();
    assert.equal(messages.at(-1).track.positionMs, 17500);
    assert.equal(messages.at(-1).track.next, "");
    socket.close();
    assert.equal(heartbeat, null);
    retry();
    socket.onopen();
    player.data = null;
    listeners.songchange();
    assert.equal(messages.at(-1).track, null);
    listeners.beforeunload();
    assert.equal(retry, null);
    assert.equal(heartbeat, null);
});
