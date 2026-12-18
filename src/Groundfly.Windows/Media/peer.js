// One isolated WebView per conversation. Native code owns credentials, signaling,
// capture and consent. The peer only accepts the samples handed to it.
(() => {
    'use strict';
    const host = window.chrome.webview;
    const post = packet => host.postMessage(packet);
    const ack = (id, dropped = false) => post({type: 'ack', id, dropped});
    class PeerFault extends Error {}
    const require = (ok, reason) => { if (!ok) throw new PeerFault(reason); };
    let pc, audio, video, mic, screen, events, created, deadline, pendingImage, speaker, barrier;
    let phase = 'idle', paused = false, switching = false, audioUntil = 0;
    const audioAcks = new Set();
    const closed = () => phase === 'closed';

    function dispose(feed) {
        if (!feed) return;
        feed.track.enabled = false;
        feed.track.stop();
        feed.writer.abort().catch(() => {});
    }
    function end(reason) {
        if (closed()) return;
        phase = 'closed';
        clearTimeout(deadline);
        for (const timer of audioAcks) clearTimeout(timer);
        audioAcks.clear();
        host.removeEventListener('message', command);
        pendingImage = null;
        if (barrier) finishBarrier(barrier, true);
        speaker?.close();
        dispose(screen);
        dispose(mic);
        pc?.close();
        post(reason ? {type: 'failed', reason} : {type: 'stopped'});
    }

    // Never forward exception messages, SDP, media or model text as diagnostics.
    function guard(work, code) {
        Promise.resolve().then(() => closed() ? undefined : work())
            .catch(error => end(error instanceof PeerFault ? error.message : code));
    }
    function timeout(reason, ms) {
        clearTimeout(deadline);
        deadline = setTimeout(() => end(reason), ms);
    }

    // Keep decoding while muted. Pausing the receiver on interruption would
    // allow the previous turn to play when the next one opens the gate.
    function output(track) {
        const unavailable = () => end('audio_output_unavailable');
        const context = new AudioContext({latencyHint: 'interactive'});
        const player = document.createElement('audio');
        const gain = context.createGain();
        gain.gain.value = 0;
        player.muted = true;
        player.srcObject = new MediaStream([track]);
        context.createMediaStreamSource(player.srcObject).connect(gain).connect(context.destination);
        // Chromium needs a playing MediaStream sink for remote Web Audio.
        // play() can remain pending until the first RTP packet arrives.
        player.play().catch(unavailable);
        track.onended = unavailable;
        const timer = setTimeout(unavailable, 2500);
        context.resume().then(() => {
            if (closed()) return;
            clearTimeout(timer);
            context.onstatechange = () => { if (context.state !== 'running') unavailable(); };
            context.onstatechange();
            publishCreated();
        }).catch(unavailable);

        const inputs = new Map(), responses = new Set(), calls = new Set();
        let enabled = false, utterance, active, receipt, eligible, pending = 0;
        function mute() {
            gain.gain.value = 0;
            utterance = active = null;
            receipt = eligible = false;
            calls.clear();
        }
        function sent({type, session, item}) {
            if (type === 'session.update' && session?.modalities) {
                enabled = session.modalities.includes('audio');
                if (!enabled) { mute(); pending = 0; }
            } else if (!enabled) {
                // A text-only task can issue many response.create requests.
                // None owns an audio slot after the desktop tools return.
                return;
            } else if (type === 'response.cancel') {
                // A cancel for the previous reply can cross a new VAD onset.
                if (!utterance) mute();
            } else if (type === 'conversation.item.create' && item?.type === 'function_call_output') {
                receipt = calls.delete(item.call_id);
            } else if (type === 'response.create') {
                gain.gain.value = 0;
                eligible = ++pending === 1 && receipt;
                receipt = false;
            }
        }
        function received({type, session, item_id: item, response}) {
            if (type === 'session.updated' && enabled && session?.modalities &&
                    !session.modalities.includes('audio')) return unavailable();
            if (type === 'error') return mute();
            if (!enabled) {
                if (type === 'input_audio_buffer.speech_started' && item) inputs.set(item, false);
                if (type === 'response.created' && response?.id) responses.add(response.id);
                return;
            }
            if (type === 'input_audio_buffer.speech_started' && item && !inputs.has(item)) {
                mute();
                inputs.set(item, true);
                utterance = item;
            } else if ((type === 'input_audio_buffer.speech_stopped' || type === 'input_audio_buffer.committed') &&
                    inputs.get(item)) {
                inputs.set(item, false);
                // response.created has no input ID. If two replies overlap,
                // drain both before a subsequent turn is eligible to speak.
                eligible = ++pending === 1 && item === utterance;
                if (item === utterance) utterance = null;
            } else if (type === 'response.created' && response?.id && !responses.has(response.id)) {
                responses.add(response.id);
                if (pending) --pending;
                gain.gain.value = 0;
                if (!eligible) return;
                eligible = false;
                if (response.status && response.status !== 'in_progress') return;
                active = response.id;
                gain.gain.value = response.modalities && !response.modalities.includes('audio') ? 0 : 1;
            } else if (type === 'response.done' && active && active === response?.id) {
                if (response.status !== 'completed') return mute();
                // Only the current tool's receipt can authorize a summary.
                // Generation may finish before its audio finishes playing.
                active = null;
                for (const call of response.output ?? [])
                    if (call.type === 'function_call' && call.status === 'completed' && call.call_id)
                        calls.add(call.call_id);
            }
        }
        return {sent, received, mute, ready: () => context.state === 'running', close() {
            clearTimeout(timer);
            mute();
            track.onended = context.onstatechange = null;
            player.pause();
            player.srcObject = null;
            track.stop();
            context.close().catch(() => {});
        }};
    }

    function publishCreated() {
        if (phase === 'connecting' && created && (!speaker || speaker.ready()) && pc.connectionState === 'connected' &&
                events.readyState === 'open') {
            phase = 'created';
            post({type: 'event', json: created});
            created = null;
        }
    }
    async function incoming(channel, raw) {
        if (closed()) return;
        const json = typeof raw === 'string' ? raw : new TextDecoder('utf-8', {fatal: true}).decode(raw);
        require(json.length <= 1048576, 'size');
        const packet = JSON.parse(json), {type} = packet;
        if (type === 'session.created') {
            require(!events && phase === 'connecting', 'creation');
            events = channel;
            created = json;
            publishCreated();
            return;
        }
        if (type === 'session.updated' && phase !== 'active') {
            require(phase === 'configuring', 'configuration');
            // The first configuration unlocks the media senders. Later updates
            // can change the tools without resetting the microphone timeline.
            mic = feed('audio');
            screen = feed('video');
            await Promise.all([audio.sender.replaceTrack(mic.track), video.sender.replaceTrack(screen.track)]);
            if (closed()) return;
            clearTimeout(deadline);
            phase = 'active';
        }
        if (phase === 'active') speaker?.received(packet);
        if (!closed()) post({type: 'event', json});
    }

    // Qwen can deliver session.created over its own txt channel. Always reply
    // on that same channel. Preserve inbound order while attaching senders.
    let reading = Promise.resolve();
    function bind(channel) {
        channel.binaryType = 'arraybuffer';
        channel.onopen = publishCreated;
        channel.onclose = () => { if (events === channel) end('channel_closed'); };
        channel.onerror = () => end('channel_error');
        channel.onmessage = ({data}) => {
            reading = reading.then(() => incoming(channel, data)).catch(() => end('invalid_event'));
        };
    }

    function prefer(transceiver, kind, preferred) {
        const {codecs} = RTCRtpSender.getCapabilities(kind);
        const rank = codec => preferred.indexOf(codec.mimeType.toLowerCase());
        const supported = codecs.filter(c => rank(c) >= 0).sort((a, b) => rank(a) - rank(b));
        if (supported.length && transceiver.setCodecPreferences)
            transceiver.setCodecPreferences([...supported, ...codecs.filter(c => rank(c) < 0)]);
    }
    async function start(playback) {
        require(phase === 'idle', 'unexpected_start');
        if (![window.MediaStreamTrackGenerator, window.AudioData, window.VideoFrame, window.RTCPeerConnection]
                .every(api => typeof api === 'function')) return end('unsupported_media');
        phase = 'gathering';
        timeout('connection_timeout', 20000);
        pc = new RTCPeerConnection({iceServers: []});
        pc.onconnectionstatechange = () => {
            if (['failed', 'disconnected', 'closed'].includes(pc.connectionState)) end('disconnected');
            else publishCreated();
        };
        pc.ondatachannel = ({channel}) => bind(channel);
        audio = pc.addTransceiver('audio', {direction: playback ? 'sendrecv' : 'sendonly'});
        // Match the 500 ms capture cadence. Without a frame-rate budget
        // Chromium's encoder can discard every other full-size desktop frame.
        video = pc.addTransceiver('video', {direction: 'sendonly', sendEncodings: [{maxFramerate: 2}]});
        prefer(audio, 'audio', ['audio/opus']);
        prefer(video, 'video', ['video/h264', 'video/vp8']);
        bind(pc.createDataChannel('oai-events'));
        // This endpoint exchanges a single offer/answer. No trickle path.
        pc.onicegatheringstatechange = () => {
            if (phase !== 'gathering' || pc.iceGatheringState !== 'complete') return;
            const sdp = pc.localDescription.sdp;
            if (!sdp.includes('a=candidate:')) return end('no_ice_candidates');
            phase = 'offered';
            post({type: 'offer', sdp});
        };
        await pc.setLocalDescription(await pc.createOffer());
    }
    async function answer(sdp) {
        require(phase === 'offered' && typeof sdp === 'string' && sdp.length <= 131072, 'answer');
        phase = 'connecting';
        await pc.setRemoteDescription({type: 'answer', sdp: sdp.trim().replace(/\r?\n/g, '\r\n') + '\r\n'});
        if (closed()) return;
        if (video.currentDirection !== 'sendonly' || !['sendrecv', 'sendonly'].includes(audio.currentDirection))
            return end('unnegotiated_tracks');
        if (audio.direction === 'sendrecv') {
            if (audio.currentDirection !== 'sendrecv' || audio.receiver.track?.readyState !== 'live')
                return end('audio_output_unavailable');
            try { speaker = output(audio.receiver.track); }
            catch { end('audio_output_unavailable'); }
        }
    }
    function sendEvent({json, id}) {
        require(events?.readyState === 'open' && ['created', 'active'].includes(phase), 'not_ready');
        require(typeof json === 'string' && json.length <= 65536 && events.bufferedAmount < 131072, 'congestion');
        const packet = JSON.parse(json), {type, session} = packet;
        if (phase === 'created') {
            require(type === 'session.update' && session?.turn_detection?.type, 'vad');
            phase = 'configuring';
            timeout('configuration_timeout', 6000);
        }
        require(['session.update', 'conversation.item.create', 'response.cancel', 'response.create'].includes(type),
            'unexpected_event');
        speaker?.sent(packet);
        events.send(json);
        ack(id);
    }

    function feed(kind) {
        const track = new MediaStreamTrackGenerator({kind});
        if (kind === 'video') track.contentHint = 'detail';
        return {track, writer: track.writable.getWriter()};
    }
    function decode(text, limit) {
        require(typeof text === 'string' && text.length && text.length <= limit, 'size');
        if (Uint8Array.fromBase64) return Uint8Array.fromBase64(text);
        const raw = atob(text), bytes = new Uint8Array(raw.length);
        for (let i = 0; i < bytes.length; i++) bytes[i] = raw.charCodeAt(i);
        return bytes;
    }
    async function pushAudio({pcm, id}) {
        const data = decode(pcm, 13656);
        require(data.length > 0 && data.length <= 10240 && data.length % 2 === 0, 'pcm');
        const now = performance.now();
        const start = Math.max(audioUntil, now);
        const until = start + data.length / 32;
        if (until - now > 320) return end('audio_backlog');
        audioUntil = until;
        const samples = new AudioData({format: 's16', sampleRate: 16000, numberOfChannels: 1,
            numberOfFrames: data.length / 2, timestamp: Math.round(start * 1000), data});
        // Do not let a stalled encoder drain an old instruction seconds later.
        const timer = setTimeout(() => end('audio_writer_stalled'), 320);
        try { await mic.writer.write(samples); }
        finally { clearTimeout(timer); samples.close(); }
        if (performance.now() - now > 320) return end('audio_writer_stalled');
        if (closed()) return;
        // The native sender waits for one ACK per block. After a short
        // desktop stall it can send 40 ms blocks every 20 ms. Backpressure
        // the next block before the 320 ms hard limit, without dropping or
        // resampling speech. Event, video and stop traffic stay independent.
        const wait = until - performance.now() - 80;
        if (wait <= 0) return ack(id);
        // A boundary between two sources can have a final block and a
        // first block in flight at once. Each ticket owns its own ACK.
        if (audioAcks.size >= 8) return end('audio_backlog');
        const credit = setTimeout(() => {
            audioAcks.delete(credit);
            if (!closed()) ack(id);
        }, Math.ceil(wait));
        audioAcks.add(credit);
    }
    function beginImage(id) {
        if (paused || switching) {
            ack(id, true);
            return null;
        }
        require(!pendingImage, 'video_backlog');
        return pendingImage = {id};
    }
    async function writeFrame(ticket, frame) {
        try { await screen.writer.write(frame); }
        catch (error) { if (pendingImage === ticket) throw error; }
        finally { frame.close(); }
        if (pendingImage === ticket) {
            pendingImage = null;
            screen.submitted = true;
            ack(ticket.id);
        }
    }
    // A frame writer ACK only accepts pixels locally. On a task transition
    // require subsequent progress at both the encoder and the RTP sender.
    // This cannot identify which frame a remote model actually consumed.
    function finishBarrier(ticket, dropped) {
        if (ticket !== barrier) return;
        barrier = null;
        clearTimeout(ticket.timer);
        clearTimeout(ticket.poll);
        if (!closed()) ack(ticket.id, dropped);
    }
    function awaitEncoding(id) {
        if (barrier || paused || switching || !screen?.submitted) return ack(id, true);
        const ticket = barrier = {id};
        const track = screen.track;
        const drop = () => finishBarrier(ticket, true);
        const timeoutMs = 2250, until = performance.now() + timeoutMs;
        ticket.timer = setTimeout(drop, timeoutMs);
        let first, last;
        async function sample() {
            const stats = await video.sender.getStats();
            if (ticket !== barrier) return;
            if (performance.now() >= until || video.sender.track !== track || track.readyState !== 'live')
                return drop();
            const rows = [...stats.values()].filter(r => r.type === 'outbound-rtp' && r.kind === 'video' &&
                r.active !== false && r.framesEncoded !== undefined);
            if (rows.length !== 1) return drop();
            const row = rows[0], counter = row.framesSent === undefined ? 'packetsSent' : 'framesSent';
            if (!row.id || !Number.isFinite(row.timestamp) ||
                ![row.framesEncoded, row[counter]].every(n => Number.isSafeInteger(n) && n >= 0)) return drop();
            if (last) {
                if (row.id !== last.id || row.ssrc !== last.ssrc ||
                    (last.framesSent === undefined) !== (row.framesSent === undefined) ||
                    row.timestamp < last.timestamp || row.framesEncoded < last.framesEncoded ||
                    row[counter] < last[counter]) return drop();
                // Earlier packet progress alone may be a retransmission.
                if (row.timestamp > last.timestamp && row.framesEncoded > first.framesEncoded &&
                    row[counter] > last[counter]) return finishBarrier(ticket, false);
            }
            first ??= row;
            last = row;
            ticket.poll = setTimeout(() => sample().catch(drop), 50);
        }
        sample().catch(drop);
    }
    async function sharedImage(event) {
        // WebView2 owns this read-only mapping. VideoFrame copies packed
        // top-down BGRX synchronously, so no mapping survives an await.
        const bytes = event.getBuffer();
        let ticket, frame;
        try {
            if (closed()) return;
            require(phase === 'active', 'media_before_ready');
            const {type, id, width, height, stamp} = event.additionalData ?? {};
            require(type === 'pixels' && Number.isSafeInteger(id) && id > 0, 'invalid_ticket');
            require(Number.isInteger(width) && width > 0 && width <= 2048 &&
                Number.isInteger(height) && height > 0 && height <= 2048 && width * height <= 2097152 &&
                bytes.byteLength === width * height * 4 && Number.isSafeInteger(stamp) && stamp >= 0, 'pixels');
            ticket = beginImage(id);
            if (!ticket) return;
            frame = new VideoFrame(bytes, {format: 'BGRX', codedWidth: width, codedHeight: height, timestamp: stamp});
        } finally {
            try { host.releaseBuffer(bytes); }
            catch (error) { frame?.close(); throw error; }
        }
        await writeFrame(ticket, frame);
    }
    async function pushImage({jpeg, id}) {
        const ticket = beginImage(id);
        if (!ticket) return;
        const data = decode(jpeg, 262144);
        require(data[0] === 255 && data[1] === 216, 'jpeg');
        let bitmap;
        try {
            bitmap = await createImageBitmap(new Blob([data], {type: 'image/jpeg'}));
            if (pendingImage !== ticket) return;
            await writeFrame(ticket, new VideoFrame(bitmap, {timestamp: Math.round(performance.now() * 1000)}));
        } catch (error) {
            if (pendingImage === ticket) throw error;
        } finally {
            bitmap?.close();
        }
    }
    async function suspend({paused: value, id}) {
        require(!switching && typeof value === 'boolean', 'switch');
        if (value === paused) return ack(id);
        switching = true;
        paused = value;
        if (barrier) finishBarrier(barrier, true);
        if (pendingImage) {
            ack(pendingImage.id, true);
            pendingImage = null;
        }
        dispose(screen);
        screen = paused ? null : feed('video');
        await video.sender.replaceTrack(screen?.track ?? null);
        switching = false;
        if (!closed()) ack(id);
    }

    // Do not serialize PCM behind asynchronous image decoding. Each completion
    // carries its own native ticket. Stop revokes all outstanding tickets.
    function command({data}) {
        if (closed()) return;
        if (data?.type === 'stop') return end();
        if (data?.type === 'start') return guard(() => start(data.playback === true), 'offer_failed');
        if (data?.type === 'answer') return guard(() => answer(data.sdp), 'answer_failed');
        if (!Number.isSafeInteger(data?.id) || data.id <= 0) return end('invalid_ticket');
        if (data.type === 'silence') {
            speaker?.mute();
            return ack(data.id);
        }
        if (data.type === 'event') return guard(() => sendEvent(data), 'event_failed');
        if (phase !== 'active') return end('media_before_ready');
        if (data.type === 'audio') return guard(() => pushAudio(data), 'audio_failed');
        if (data.type === 'video') return guard(() => pushImage(data), 'video_failed');
        if (data.type === 'encoded') return awaitEncoding(data.id);
        if (data.type === 'suspend') return guard(() => suspend(data), 'suspension_failed');
        end('unknown_command');
    }
    window.addEventListener('pagehide', () => end(), {once: true});
    host.addEventListener('message', command);
    // Keep draining late mappings after stop, without forwarding their pixels.
    host.addEventListener('sharedbufferreceived', event => sharedImage(event)
        .catch(error => end(error instanceof PeerFault ? error.message : 'video_failed')));
    post({type: 'ready'});
})();
