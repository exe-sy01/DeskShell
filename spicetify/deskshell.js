// NAME: DeskShell
// DESCRIPTION: Share playback details and control Spotify from DeskShell's Music tab.

(() => {
    const pairingKey = "__DESKSHELL_PAIRING_KEY__";
    let paired = false, challenge, itemUri, itemUid, controlId, refresh;
    let queue = [], queueSignature, queueBusy = false;
    const results = new Map();
    const text = value => typeof value === "string" ? value.replace(/\s+/g, " ").trim().slice(0, 240) : "";
    const ms = value => Math.max(0, Math.min(86400000, Math.round(Number(value) || 0)));
    const read = getter => {
        try { return getter(); } catch { return undefined; }
    };

    function artist(item) {
        const names = item?.artists?.map(a => text(a.name)).filter(Boolean);
        if (names?.length) return text(names.join(", "));
        const meta = item?.metadata || {};
        const parts = [meta.artist_name];
        for (let i = 1; i < 10 && meta["artist_name:" + i]; i++) parts.push(meta["artist_name:" + i]);
        return text(parts.filter(Boolean).join(", "));
    }

    const state = player => read(() => player.origin._state) ?? player.data;

    function snapshot(player) {
        const data = state(player);
        const item = data?.item;
        if (item?.uri !== itemUri || item?.uid !== itemUid) {
            itemUri = item?.uri;
            itemUid = item?.uid;
            controlId = paired && itemUri ? crypto.randomUUID() : null;
        }
        const meta = item?.metadata || {};
        const title = text(meta.title || item?.name);
        if (!title || item?.type === "ad") return null;

        const queued = read(() => window.Spicetify.Queue.nextTracks[0]);
        const next = queued?.contextTrack ?? queued ?? data.nextItems?.[0];
        const nextTitle = text(next?.metadata?.title || next?.name);
        const context = data.context?.metadata;
        const playing = read(() => player.isPlaying()) ?? data.isPaused === false;
        return {
            ...(paired && controlId ? { controlId, canSave: itemUri.startsWith("spotify:track:") } : {}),
            title, artist: artist(item), album: text(meta.album_title || item.album?.name),
            context: text(context?.context_description || context?.name || meta.context_description),
            next: nextTitle ? text([nextTitle, artist(next)].filter(Boolean).join(" — ")) : "",
            saved: (read(() => player.getHeart()) ?? (meta["collection.in_collection"] === "true")) === true,
            shuffle: (read(() => player.getShuffle()) ?? data.shuffle) === true,
            repeat: Number(read(() => player.getRepeat()) ?? data.repeat) || 0,
            durationMs: ms(read(() => player.getDuration()) || data.duration || item.duration?.milliseconds || meta.duration),
            positionMs: ms(read(() => player.getProgress()) ?? data.positionAsOfTimestamp),
            speed: playing && !data.isBuffering ? Math.min(5, Math.max(0, Number(data.speed) || 1)) : 0
        };
    }

    let socket, timer, retry, player, stopped = false, delay = 1000;

    // Keep Spotify identifiers here. The notch gets short-lived row IDs only.
    function queueRows() {
        const tracks = window.Spicetify.Queue?.nextTracks;
        if (!Array.isArray(tracks)) return [];
        const rows = [];
        const api = window.Spicetify.Player.origin;
        const canSkip = typeof api?.skipToNext === "function";
        // Spotify's edit matcher compares UIDs if both have one, otherwise URIs.
        // Check even hidden rows beyond the display limit so a removal can't affect two copies.
        const uids = new Map(), uris = new Map(), missingUid = new Set();
        for (const entry of tracks) {
            const t = entry?.contextTrack ?? entry;
            if (!t?.uri) continue;
            uris.set(t.uri, (uris.get(t.uri) ?? 0) + 1);
            if (t.uid) uids.set(t.uid, (uids.get(t.uid) ?? 0) + 1);
            else missingUid.add(t.uri);
        }
        const seen = new Set();
        for (const entry of tracks) {
            const item = entry?.contextTrack ?? entry;
            const uri = item?.uri;
            if (typeof uri !== "string" || !/^spotify:(track|episode|local):/.test(uri)) continue;
            const uid = item.uid || null;
            // Spotify picks the first matching URI when no queue UID is specified.
            const identity = JSON.stringify([uri, uid]);
            const selectable = canSkip && !seen.has(identity) && (uid !== null || !seen.has(uri));
            seen.add(identity);
            seen.add(uri);
            const title = text(item.metadata?.title || item.name).slice(0, 96);
            if (!title) continue;
            const unique = uid ? uids.get(uid) === 1 && !missingUid.has(uri) : uris.get(uri) === 1;
            rows.push({ uri, uid, title, artist: artist(item).slice(0, 80), selectable,
                movable: unique && typeof api?.reorderQueue === "function",
                removable: unique && typeof api?.removeFromQueue === "function" });
            if (rows.length === 100) break;
        }
        return rows;
    }

    function queueChanges(track) {
        if (!track?.controlId) {
            queue = [];
            queueSignature = undefined;
            return undefined;
        }
        const rows = read(queueRows) ?? [];
        const signature = JSON.stringify([track.controlId, rows]);
        if (signature === queueSignature) return undefined;
        queueSignature = signature;
        queue = rows.map(row => ({ ...row, id: crypto.randomUUID() }));
        return queue.map(({ id, title, artist, selectable, movable, removable }) =>
            ({ id, title, artist, selectable, movable, removable }));
    }

    async function queueAction(player, action, value) {
        if (queueBusy) return send("Waiting for Spotify…");
        const rows = read(queueRows);
        if (!rows || JSON.stringify([controlId, rows]) !== queueSignature)
            return send("Queue changed. Choose again.");
        const id = action === "move" ? value?.id : value;
        const row = queue.find(r => r.id === id);
        if (!row) return send("Queue changed. Choose again.");
        const ref = ({ uri, uid }) => ({ uri, uid });
        queueBusy = true;
        try {
            if (action === "queue" && row.selectable) {
                await player.origin.skipToNext(ref(row));
            } else if (action === "remove" && row.removable) {
                await player.origin.removeFromQueue([ref(row)]);
            } else if (action === "move" && row.movable) {
                const anchor = queue.find(r => r.id === value.anchor);
                if (!anchor?.movable || anchor === row || typeof value.after !== "boolean") return;
                const position = value.after ? { after: ref(anchor) } : { before: ref(anchor) };
                await player.origin.reorderQueue([ref(row)], position);
            } else return;
            send();
            clearTimeout(refresh);
            refresh = setTimeout(send, 400);
        } catch {
            send(action === "queue" ? "Spotify couldn't skip to that song." : "Spotify couldn't edit the queue.");
        } finally {
            queueBusy = false;
        }
    }

    // The search route loads lazily. Use the client's search box query when it hasn't loaded yet.
    async function searchSongs(query) {
        const { GraphQL: graph, CosmosAsync } = window.Spicetify;
        const defs = graph?.Definitions;
        const definition = defs?.searchTracks ?? defs?.searchDesktop ?? defs?.searchSuggestions ?? defs?.searchModalResults;
        let items;
        if (definition && graph.Request) {
            const response = await graph.Request(definition, {
                searchTerm: query, query, limit: 20, offset: 0, numberOfTopResults: 20,
                includeAudiobooks: false, includeAuthors: false, includePreReleases: false,
                includeAlbumPreReleases: false, includeArtistHasConcertsField: false, includeEpisodeContentRatingsV2: false
            });
            const search = response?.data?.searchV2;
            items = search?.tracksV2?.items ?? search?.topResultsV2?.itemsV2;
        } else {
            const response = await CosmosAsync.get("https://api.spotify.com/v1/search?type=track&limit=10&q=" + encodeURIComponent(query));
            items = response?.tracks?.items;
        }
        if (!Array.isArray(items)) throw new Error("Search unavailable");
        const songs = new Map();
        for (const entry of items) {
            const t = entry?.item?.data ?? entry?.data ?? entry?.track ?? entry;
            if (!/^spotify:track:[A-Za-z0-9]{22}$/.test(t?.uri) || t.playability?.playable === false ||
                t.is_playable === false || !text(t.name)) continue;
            const artists = t.artists?.items ?? t.artists ?? [];
            songs.set(t.uri, {
                title: text(t.name),
                artist: text(artists.map(a => a.profile?.name ?? a.name).filter(Boolean).join(", ")),
                album: text(t.albumOfTrack?.name ?? t.album?.name)
            });
            if (songs.size === 20) break;
        }
        return songs;
    }

    async function catalog(client, p, msg) {
        const { requestId, action, value } = msg;
        if (typeof requestId !== "string" || !/^[a-f0-9]{32}$/.test(requestId)) return;
        const reply = (ok, songs) => {
            if (client === socket && client.readyState === WebSocket.OPEN)
                client.send(JSON.stringify({ replyTo: requestId, ok, songs }));
        };
        if (typeof value !== "string") return reply(false);
        try {
            if (action === "search") {
                const query = value.trim();
                if (!query || query.length > 120) return reply(false);
                const matches = await searchSongs(query);
                if (client !== socket || !paired) return;
                const songs = [];
                for (const [uri, song] of matches) {
                    const id = crypto.randomUUID();
                    results.set(id, uri);
                    if (results.size > 100) results.delete(results.keys().next().value);
                    songs.push({ id, ...song });
                }
                reply(true, songs);
            } else {
                // Accept only a handle issued for a result from this connection.
                const uri = results.get(value);
                if (!uri || queueBusy) return reply(false);
                queueBusy = true;
                try {
                    await p.origin.addToQueue([{ uri, uid: null }]);
                    results.delete(value);
                    reply(true);
                    send();
                    clearTimeout(refresh);
                    refresh = setTimeout(send, 400);
                } finally { queueBusy = false; }
            }
        } catch { reply(false); }
    }

    // Only accept commands from a DeskShell instance that knows this installation's key.
    // Do not put Spotify URIs, login credentials or the pairing key on the wire.
    async function receive(client, raw) {
        if (client !== socket || typeof raw !== "string" || raw.length > 1536) return;
        try {
            const msg = JSON.parse(raw);
            if (!paired) {
                if (!challenge || typeof msg.proof !== "string") return;
                const nonce = challenge;
                challenge = null;
                const bytes = s => Uint8Array.from(atob(s), c => c.charCodeAt(0));
                const key = await crypto.subtle.importKey("raw", bytes(pairingKey),
                    { name: "HMAC", hash: "SHA-256" }, false, ["verify"]);
                if (!await crypto.subtle.verify("HMAC", key, bytes(msg.proof), new TextEncoder().encode(nonce))
                    || client !== socket || client.readyState !== WebSocket.OPEN) return;
                paired = true;
                itemUri = null;
                send();
                return;
            }
            const p = window.Spicetify.Player;
            const track = snapshot(p);
            if (msg.action === "search" || msg.action === "enqueue") {
                if (!track?.controlId || msg.controlId !== track.controlId) return;
                return await catalog(client, p, msg);
            }
            if (!track?.controlId || msg.controlId !== track.controlId) return;
            const value = msg.value;
            switch (msg.action) {
                case "save":
                    if (!track.canSave || typeof value !== "boolean") return;
                    await p.setHeart(value);
                    break;
                case "shuffle":
                    if (typeof value !== "boolean") return;
                    await p.setShuffle(value);
                    break;
                case "repeat":
                    if (![0, 1, 2].includes(value)) return;
                    await p.setRepeat(value);
                    break;
                case "seek":
                    if (!Number.isInteger(value) || value < 0 || value >= track.durationMs) return;
                    await p.seek(value);
                    break;
                case "queue":
                case "remove":
                case "move":
                    await queueAction(p, msg.action, value);
                    return;
                default: return;
            }
            // Some player methods return before Spotify publishes the changed state.
            clearTimeout(refresh);
            refresh = setTimeout(send, 300);
        } catch { /* Ignore malformed messages or unavailable player methods. */ }
    }
    function send(error) {
        if (socket?.readyState !== WebSocket.OPEN || socket.bufferedAmount > 0) return;
        // Spicetify replaces the Player wrapper while Spotify finishes loading.
        const track = read(() => snapshot(window.Spicetify.Player)) ?? null;
        socket.send(JSON.stringify({ version: 1, track, queue: queueChanges(track),
            queueError: typeof error === "string" ? error : undefined }));
    }

    function reconnect() {
        paired = false;
        results.clear();
        challenge = controlId = itemUri = itemUid = null;
        queue = [];
        queueSignature = undefined;
        clearTimeout(refresh);
        clearInterval(timer);
        if (stopped) return;
        retry = setTimeout(connect, delay);
        delay = Math.min(30000, delay * 2);
    }

    function connect() {
        if (!player) {
            player = window.Spicetify?.Player;
            if (!player?.addEventListener) {
                player = null;
                retry = setTimeout(connect, 500);
                return;
            }
            player.addEventListener("songchange", send);
            player.addEventListener("onplaypause", send);
        }
        try { socket = new WebSocket("ws://127.0.0.1:47391/"); }
        catch { reconnect(); return; }
        socket.onopen = () => {
            delay = 1000;
            if (pairingKey.length === 44 && window.crypto?.subtle) {
                challenge = crypto.randomUUID();
                socket.send(JSON.stringify({ challenge }));
            }
            send();
            // Also catches seeks, queue edits and mode changes without using 10 Hz progress events.
            timer = setInterval(send, 3000);
        };
        socket.onmessage = event => receive(event.target, event.data);
        socket.onclose = reconnect;
    }

    window.addEventListener("beforeunload", () => {
        stopped = true;
        clearTimeout(retry);
        clearTimeout(refresh);
        clearInterval(timer);
        player?.removeEventListener?.("songchange", send);
        player?.removeEventListener?.("onplaypause", send);
        socket?.close();
    });
    connect();
})();
