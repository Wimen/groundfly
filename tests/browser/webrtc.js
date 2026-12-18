// Replace only the WebView2 boundary. peer.js itself is loaded unchanged.
// Native tasks can edit only the isolated test form. No desktop or microphone is opened.
({live, wav, followup, relay, test, secondSpeech = false, refreshTools = false, vad = 'semantic_vad'}) => {
    const start = performance.now();
    const now = () => Math.round(performance.now() - start);
    const out = {peer: live ? 'qwen' : 'local', test};
    const returning = test === 'native-return';
    const followupMs = returning ? atob(followup).length / 32 : 0;
    const task = returning || test === 'native-task';
    const native = task || test === 'native';
    const duplex = test === 'playback' || test === 'unavailable';
    const raw = ['pixels', 'early_pixels', 'bad_pixels'].includes(test);
    const width = raw ? 1280 : 640, height = raw ? 720 : 480;
    const host = window.chrome.webview = new EventTarget();
    const Peer = RTCPeerConnection;
    const ice = relay && {iceTransportPolicy: 'relay', iceServers: [relay]};
    const remote = live ? null : new Peer(ice || {iceServers: []});
    let sender, id = 0, clipAt, call, response, final, stopped, sawFirst, sawChange, movedAt, quiet;
    const acks = new Map();
    const result = Promise.withResolvers();
    const stop = error => { if (error) out.error = error; result.resolve(); };
    const timer = setTimeout(() => stop('timeout'), 30000);
    const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
    const pcm = atob(wav), silence = btoa('\0'.repeat(1280));
    const [a, b, flip] = crypto.getRandomValues(new Uint16Array(3));
    const label = 'A' + (1000 + a % 9000);
    const finalBottom = Boolean(flip & 1);
    const post = data => host.dispatchEvent(new MessageEvent('message', {data}));
    const send = message => {
        const ticket = Promise.withResolvers();
        acks.set(++id, ticket);
        post({...message, id});
        return ticket.promise;
    };
    const event = data => send({type: 'event', json: JSON.stringify(data)});
    window.RTCPeerConnection = class extends Peer {
        constructor(options) { super(ice || options); sender = this; }
    };

    function paint(bottom) {
        const canvas = document.createElement('canvas');
        canvas.width = width;
        canvas.height = height;
        const ctx = canvas.getContext('2d');
        ctx.scale(width / 640, height / 480);
        ctx.fillStyle = '#f8f9fc';
        ctx.fillRect(0, 0, 640, 480);
        ctx.font = 'bold 44px sans-serif';
        ctx.textAlign = 'center';
        for (const y of [60, 300]) {
            const target = bottom === (y === 300);
            ctx.fillStyle = target ? '#135bdf' : '#747a81';
            ctx.fillRect(160, y, 320, 120);
            ctx.fillStyle = 'white';
            ctx.fillText(target ? label : 'B' + (1000 + b % 9000), 320, y + 75);
        }
        if (!raw) return canvas.toDataURL('image/jpeg', 0.9).split(',')[1];
        const bytes = ctx.getImageData(0, 0, width, height).data;
        for (let i = 0; i < bytes.length; i += 4) {
            const red = bytes[i];
            bytes[i] = bytes[i + 2];
            bytes[i + 2] = red;
            bytes[i + 3] = 0; // BGRX ignores the unused high byte.
        }
        return bytes.buffer;
    }
    const initial = paint(!finalBottom), moved = paint(finalBottom);
    const microphone = data => send({type: 'audio', pcm: data});
    const mappings = new Set();
    let stamp;
    host.releaseBuffer = buffer => {
        if (!mappings.delete(buffer)) return stop('double_release');
        structuredClone(buffer, {transfer: [buffer]}); // invalidate the mapping
        out.released = (out.released || 0) + 1;
    };
    function pixels(image, ticketId) {
        const buffer = image.slice(0, test === 'bad_pixels' ? -1 : image.byteLength);
        mappings.add(buffer);
        stamp = Math.round(performance.now() * 1000);
        host.dispatchEvent(Object.assign(new Event('sharedbufferreceived'), {
            getBuffer: () => buffer, additionalData: {type: 'pixels', id: ticketId, width, height, stamp}
        }));
        if (buffer.byteLength) stop('held_mapping');
    }
    function picture(image) {
        if (!raw) return send({type: 'video', jpeg: image});
        const ticket = Promise.withResolvers();
        acks.set(++id, ticket);
        pixels(image, id);
        return ticket.promise;
    }

    // Match the 16 kHz mono PCM16 sender. Keep sending silence so VAD can
    // close the spoken request without a manual commit on the data channel.
    let replayRequested = false;
    const fresh = test.startsWith('continuation') && window.freshVideo({
        now, out, stop, send: event, stats: () => sender.getStats(), quiet: () => quiet, live,
        barrier: () => send({type: 'encoded'}), vad, refreshTools,
        replay: secondSpeech ? () => { replayRequested = true; } : null
    });
    async function stream() {
        const offset = 320;
        const boundary = offset + pcm.length / 32;
        clipAt = now() + boundary;
        let origin = offset;
        for (let ms = 0; !stopped && !final; ms += 40) {
            await wait(clipAt - boundary + ms - now());
            if (stopped || final) return;
            // The positive control replays the checksum-verified recording
            // over the same Opus track. No manual audio commit or new offer.
            if (replayRequested) {
                if (!quiet || out.secondAudioStartMs != null) return stop('unexpected_speech');
                replayRequested = quiet = false;
                origin = ms;
                out.secondAudioStartMs = now();
            }
            const i = (ms - origin) * 32;
            await microphone(i < 0 || i >= pcm.length ? silence : btoa(pcm.slice(i, i + 1280).padEnd(1280, '\0')));
            if (i >= pcm.length && !quiet) {
                quiet = true;
                if (out.secondAudioStartMs != null) out.secondAudioEndMs = now();
            }
        }
    }
    async function frames() {
        while (!stopped && !final) {
            if (now() >= clipAt - 1200) movedAt ??= now();
            const frame = fresh ? fresh.picture() : (movedAt ? moved : initial);
            if ((await picture(frame)).dropped) return stop('dropped_frame');
            // Keep publishing while the independent control path awaits RTP.
            if (fresh && !stopped) fresh.submitted(frame).catch(() => stop('source_error'));
            await wait(500);
        }
    }

    // A real peer decodes actual RTP. Only the model decision is synthetic.
    const meter = new AudioContext();
    const analyser = meter.createAnalyser();
    const samples = new Float32Array(analyser.fftSize);
    const player = document.createElement('audio'), viewer = document.createElement('video');
    player.muted = player.autoplay = viewer.muted = viewer.autoplay = true;
    let sampler, heard, cancelled, emit, monitor, speaker, delivered;
    if (duplex || returning) {
        // Meter the production output immediately before the speaker. Never
        // play a test signal through a physical audio device.
        window.AudioContext = class extends AudioContext {
            constructor(...args) {
                super(...args);
                speaker = this;
                monitor = this.createAnalyser();
                monitor.connect(this.createMediaStreamDestination());
            }
            get destination() { return monitor; }
        };
    }
    function propose(id, call_id, step) {
        const proposal = {call_id, name: 'propose_steps', arguments: JSON.stringify({steps: [step]})};
        emit({type: 'response.created', response: {id}});
        emit({type: 'response.function_call_arguments.done', response_id: id, ...proposal});
        emit({type: 'response.done', response: {id, status: 'completed',
            output: [{type: 'function_call', status: 'completed', ...proposal}]}});
    }
    async function inboundStats() {
        const stats = [...(await remote.getStats()).values()].filter(r => r.type === 'inbound-rtp');
        out.decodedFrames = stats.find(r => r.kind === 'video')?.framesDecoded;
        out.receivedAudioPackets = stats.find(r => r.kind === 'audio')?.packetsReceived;
    }

    // Only the answering peer is scripted. It must actually see the editor
    // open and the field change over RTP before returning either decision.
    const goal = '等待打开文档，再输入项目复盘';
    let phase = 'speech', index = 0, audioAtInvite, waitingAt;
    let original, tracks, heardAgain;
    function audible() {
        monitor.getFloatTimeDomainData(samples);
        return samples.some(x => Math.abs(x) > 0.02);
    }
    function taskEvent(packet) {
        if (phase === 'update' && packet.type === 'session.update') {
            const s = packet.session;
            if (s.audio || s.turn_detection !== undefined || s.modalities?.join() !== 'text' ||
                s.tools?.map(t => t.function.name).sort().join() !== 'control_task,propose_steps' ||
                sender.getSenders().filter(s => s.track?.readyState === 'live').length !== 2)
                return stop('task_update');
            tracks = sender.getSenders().map(s => s.track);
            phase = 'receipt';
            return emit({type: 'session.updated'});
        }
        if (returning && phase === 'done' && packet.type === 'session.update') {
            const s = packet.session;
            if (Object.keys(s).sort().join() !== 'instructions,modalities,tools' ||
                Object.keys(s).some(k => JSON.stringify(s[k]) !== JSON.stringify(original[k])) ||
                tracks.some(t => t.readyState !== 'live' || !sender.getSenders().some(s => s.track === t)) ||
                audible()) return stop('restore_update');
            out.desktopRestored = true;
            phase = 'listen';
            heard = false;
            return emit({type: 'session.updated', session: s});
        }
        if (phase === 'receipt' && packet.type === 'conversation.item.create') {
            const item = packet.item, data = JSON.parse(item.output);
            if (item.type !== 'function_call_output' || item.call_id !== ['invite','wait','edit','finish'][index] ||
                data.outcome !== (index === 1 ? 'Changed' : 'Done')) return stop('task_receipt');
            out.receipts = index + 1;
            if (index === 3) {
                if (!data.turn_complete || data.observation) return stop('task_terminal');
                phase = 'done';
                out.taskDone = true;
                return;
            }
            if (out.encoderBarriers !== index + 1) return stop('task_barrier');
            const v = data.observation;
            if (v?.goal !== goal || v.frame !== index + 1 || v.facts !== ['waiting','editor','edited'][index] ||
                v.previous !== ['Start','Changed','Done'][index]) return stop('task_observation');
            phase = 'request';
            return;
        }
        if (phase !== 'request' || packet.type !== 'response.create') return stop('task_order');
        out.requests = index + 1;
        phase = 'video';
    }
    async function taskFrame(ctx) {
        if (phase === 'listen' && heard) {
            // Require new incoming speech and the blue target on a different
            // surface, decoded on this same peer after the task receipt.
            heardAgain ??= now();
            if (now() - heardAgain < 200) return;
            if (!out.newSpeechMs) {
                out.newSpeechMs = now();
                emit({type: 'input_audio_buffer.speech_started', item_id: 'followup'});
            }
            if (now() - heardAgain < followupMs || samples.some(v => Math.abs(v) > 0.02)) return;
            const blue = y => {
                const [r, , b] = ctx.getImageData(9, y, 1, 1).data;
                return b - r > 100;
            };
            const bottom = blue(18);
            if (blue(6) === bottom || bottom !== finalBottom || audible()) return stop('followup_media');
            phase = 'ordinary';
            clearInterval(sampler);
            await inboundStats();
            await outboundStats();
            if (out.error) return stop(out.error);
            emit({type: 'input_audio_buffer.speech_stopped', item_id: 'followup'});
            emit({type: 'input_audio_buffer.committed', item_id: 'followup'});
            return propose('vision', 'mark', {action: 'point', value: label, shape: 'circle', x: 500, y: bottom ? 750 : 250});
        }
        const [r, g, b] = ctx.getImageData(2, 2, 1, 1).data;
        const state = b - r > 100 ? 0 : r - b > 120 ? 1 : g - r > 65 ? 2 : -1;
        if (phase === 'speech' && heard && clipAt && state === 0) {
            phase = 'update';
            await inboundStats();
            audioAtInvite = out.receivedAudioPackets;
            out.vadStopMs = now();
            emit({type: 'input_audio_buffer.speech_stopped', item_id: 'utterance'});
            emit({type: 'input_audio_buffer.committed', item_id: 'utterance'});
            return propose('invitation', 'invite', {action: 'collaborate', value: goal});
        }
        if (phase !== 'video' || state !== index) return;
        phase = 'receipt';
        if (index === 0) waitingAt = now();
        else {
            // The body colour alone cannot certify a visible edit. Compare
            // the inside of the input, clear of its border and label.
            const x = viewer.videoWidth / 640, y = viewer.videoHeight / 480;
            ctx.drawImage(viewer, 76*x, 204*y, 164*x, 36*y, 0, 0, 164, 36);
            const field = ctx.getImageData(0, 0, 164, 36).data;
            let ink = 0;
            for (let i = 0; i < field.length; i += 4) if (field[i] < 125) ++ink;
            if (index === 1 ? ink > 10 : ink < 60) return stop('task_field_pixels');
            if (index === 2) out.textVisible = true;
        }
        if (index === 1) out.waitMs = now() - waitingAt;
        if (index === 2) {
            await inboundStats();
            await outboundStats();
            if (out.error || !(out.receivedAudioPackets > audioAtInvite && out.decodedFrames >= 3))
                return stop(out.error || 'task_media');
        }
        const step = [{action: 'wait', value: '请打开文档'}, {action: 'type', value: '项目复盘'},
            {action: 'finish', value: '已核对'}][index++];
        propose('task-' + index, ['wait','edit','finish'][index - 1], step);
    }

    async function localAnswer(offer) {
        const txt = remote.createDataChannel('txt');
        emit = event => txt.send(JSON.stringify(event));
        const reader = fresh && window.freshReader({test, stop, viewer, emit, secondSpeech, refreshTools});
        let firstRead = false;
        txt.onopen = () => emit({type: 'session.created'});
        remote.ontrack = ({track}) => {
            const stream = new MediaStream([track]);
            if (track.kind === 'video') {
                viewer.srcObject = stream;
                // Invisible, muted video can remain parked on its empty first frame.
                viewer.play().catch(() => stop('video_playback'));
            }
            else {
                player.srcObject = stream;
                meter.createMediaStreamSource(stream).connect(analyser);
            }
        };
        txt.onmessage = async ({data}) => {
            const packet = JSON.parse(data);
            if (reader && (firstRead || packet.type !== 'session.update')) return reader.control(packet);
            if (duplex && out.readyMs != null) return;
            if (task && phase !== 'speech' && phase !== 'ordinary') return taskEvent(packet);
            if (native && packet.type === 'conversation.item.create') {
                const item = packet.item;
                if (out.receipt || item?.type !== 'function_call_output' || item.call_id !== 'mark' ||
                    JSON.parse(item.output).outcome !== 'Pointed') return stop('invalid_receipt');
                out.receipt = true;
                return;
            }
            if (native && packet.type === 'response.create') {
                if (!out.receipt || out.summary) return stop('unexpected_summary');
                out.summary = true;
                emit({type: 'response.created', response: {id: 'summary'}});
                if (returning) {
                    await wait(200);
                    if (!audible()) return stop('missing_restored_sound');
                    out.restoredPlayback = true;
                }
                emit({type: 'response.done', response: {id: 'summary', status: 'completed',
                    output: [{type: 'message', content: [{type: 'text', text: 'Marked'}]}]}});
                return;
            }
            if (packet.type === 'response.cancel') { cancelled = true; return; }
            if (packet.type !== 'session.update' ||
                packet.session?.turn_detection?.type !== (fresh ? vad : native ? 'semantic_vad' : 'server_vad') ||
                sender.getSenders().some(s => s.track)) return stop('unexpected_media');
            if (test === 'early' || test === 'early_pixels' || test === 'missing') return;
            if (native && (packet.session.audio || packet.session.tools?.[0]?.function?.name !== 'propose_steps'))
                return stop('unexpected_config');
            if (returning) {
                original = packet.session;
                if (original.modalities.join() !== 'text,audio') return stop('missing_playback');
            }
            emit({type: 'session.updated'});
            if (test === 'disconnect') return setTimeout(() => txt.close(), 150);
            if (['backlog', 'audio-catchup', 'audio-stall', 'audio-stop', 'bad_pixels', 'encoder'].includes(test) || duplex) return;
            const ctx = document.createElement('canvas').getContext('2d', {willReadFrequently: true});
            sampler = setInterval(async () => {
                analyser.getFloatTimeDomainData(samples);
                const loud = samples.some(v => Math.abs(v) > 0.02);
                heard ||= loud;
                if (native && heard && !out.vadStartMs) {
                    out.vadStartMs = now();
                    emit({type: 'input_audio_buffer.speech_started', item_id: 'utterance'});
                }
                if (viewer.readyState < 2) return;
                if (reader) {
                    if (firstRead) return reader.audio(loud, quiet);
                    if (!heard || loud || !quiet) return;
                    firstRead = true;
                    return reader.start();
                }
                ctx.drawImage(viewer, 0, 0, 32, 24);
                if (task) return taskFrame(ctx).catch(() => stop('task_frame'));
                const blue = y => {
                    const [r, , b] = ctx.getImageData(9, y, 1, 1).data;
                    return b - r > 100;
                };
                const top = blue(6), bottom = blue(18);
                if (top === bottom) return;
                if (bottom !== finalBottom) sawFirst = true;
                else if (sawFirst && !sawChange) {
                    sawChange = true;
                    if (movedAt) out.moveToDecodeMs = now() - movedAt;
                }
                if (!sawChange || !clipAt || now() < clipAt) return;
                clearInterval(sampler);
                await inboundStats();
                if (!(heard && out.receivedAudioPackets > 0 && out.decodedFrames >= 2)) return stop('missing_media');
                if (raw && (viewer.videoWidth !== width || viewer.videoHeight !== height)) return stop('downscaled');

                if (native) {
                    await outboundStats();
                    if (out.error) return stop(out.error);
                    out.vadStopMs = now();
                    emit({type: 'input_audio_buffer.speech_stopped', item_id: 'utterance'});
                    emit({type: 'input_audio_buffer.committed', item_id: 'utterance'});
                }
                propose('vision', 'mark', {action: 'point', value: label, shape: 'circle', x: 500, y: bottom ? 750 : 250});
            }, 75);
        };
        await remote.setRemoteDescription({type: 'offer', sdp: offer});
        const receiver = kind => remote.getTransceivers().find(t => t.receiver.track.kind === kind);
        if (test === 'vp8') {
            receiver('video').setCodecPreferences(RTCRtpReceiver.getCapabilities('video').codecs
                .filter(c => c.mimeType.toLowerCase() === 'video/vp8'));
        }
        if (test === 'playback' || returning) {
            // A continuous remote tone makes leakage across turns observable.
            const tone = meter.createOscillator(), feed = meter.createMediaStreamDestination();
            tone.connect(feed);
            tone.start();
            const audio = receiver('audio');
            audio.direction = 'sendrecv';
            await audio.sender.replaceTrack(feed.stream.getAudioTracks()[0]);
        }
        await remote.setLocalDescription(await remote.createAnswer());
        while (remote.iceGatheringState !== 'complete' && !stopped) await wait(20);
        return {sdp: remote.localDescription.sdp};
    }

    async function playback() {
        let seq = 0;
        const vad = (name, item_id) => emit({type: 'input_audio_buffer.' + name, item_id});
        const talk = id => { vad('speech_started', id); vad('speech_stopped', id); vad('committed', id); };
        const reply = (id, modalities) => emit({type: 'response.created', response: {id, modalities}});
        const check = async audible => {
            // Wait for the ordered channel and at least two analyser windows.
            emit({type: 'test.barrier', event_id: ++seq});
            while (delivered !== seq && !stopped) await wait(5);
            await wait(125);
            monitor.getFloatTimeDomainData(samples);
            if (audible !== samples.some(x => Math.abs(x) > 0.02)) throw Error();
            out.playbackChecks = seq;
        };
        const tool = id => emit({type: 'response.done', response: {id, status: 'completed',
            output: [{type: 'function_call', status: 'completed', call_id: id}]}});
        const summary = async call_id => {
            await event({type: 'conversation.item.create', item: {type: 'function_call_output', call_id}});
            await event({type: 'response.create'});
            reply(call_id + '-summary');
        };
        stream().catch(() => stop('source_error'));
        await wait(350);
        await check(false);
        talk('first'); reply('a'); await check(true);
        await send({type: 'silence'}); await check(false);
        reply('a'); reply('orphan'); await check(false);
        vad('speech_started', 'second'); vad('committed', 'second');
        reply('a'); await check(false);
        reply('b'); await check(true);
        vad('speech_started', 'third'); await check(false);
        await event({type: 'response.cancel'});
        vad('speech_stopped', 'third'); reply('c'); await check(true);
        await event({type: 'response.cancel'}); await check(false);
        talk('fourth'); talk('fifth'); reply('d'); reply('e'); await check(false);
        talk('sixth'); reply('f'); tool('f'); await check(true);
        await send({type: 'silence'}); await summary('f'); await check(false);
        talk('seventh'); reply('g', ['text']); tool('g'); await check(false);
        await summary('g'); await check(true);
        await event({type: 'session.update', session: {modalities: ['text']}});
        talk('text-only'); reply('h'); await check(false);
        await summary('h'); await check(false);
        await event({type: 'session.update', session: {modalities: ['text', 'audio']}});
        await check(false);
        talk('after-task'); reply('h-summary'); await check(false);
        reply('fresh'); await check(true);
        const inbound = [...(await sender.getStats()).values()].find(r => r.type === 'inbound-rtp' && r.kind === 'audio');
        out.remoteAudioPackets = inbound?.packetsReceived;
        if (!(out.remoteAudioPackets > 0)) return stop('missing_remote_sound');
        stop();
    }

    // Hold a JPEG decode or raw write open. An audio ACK must win, suspension must drop
    // the old image and detach video, while data and microphone remain usable.
    async function interrupt() {
        const gate = Promise.withResolvers();
        const decoding = Promise.withResolvers();
        const original = window.createImageBitmap;
        const write = WritableStreamDefaultWriter.prototype.write;
        let held;
        if (raw) WritableStreamDefaultWriter.prototype.write = async function(frame) {
            if (frame instanceof VideoFrame) {
                if (frame.timestamp !== stamp) return stop('wrong_timestamp');
                held = frame;
                decoding.resolve();
                await gate.promise;
            }
            return write.call(this, frame);
        };
        else window.createImageBitmap = async blob => {
            decoding.resolve();
            await gate.promise;
            return original(blob);
        };
        const pending = picture(initial);
        await decoding.promise;
        await microphone(silence);
        await send({type: 'suspend', paused: true});
        gate.resolve();
        window.createImageBitmap = original;
        WritableStreamDefaultWriter.prototype.write = write;
        if (!(await pending).dropped || !(await picture(moved)).dropped ||
            sender.getSenders().some(s => s.track?.kind === 'video')) return stop('late_frame');
        await event({type: 'response.cancel'});
        await microphone(silence);
        while (!cancelled && !stopped) await wait(10);
        out.cancelled = Boolean(cancelled);
        if (raw) {
            if (!held || held.codedWidth) return stop('held_frame');
            await send({type: 'suspend', paused: false});
            if ((await picture(initial)).dropped) return stop('resume_failed');
        }
        stop();
    }

    // The continuation cases use real counters. Here script counter edge cases
    // on the same sender so slow, reset and suspended tracks are deterministic.
    async function encoder() {
        await picture(initial);
        const video = sender.getSenders().find(s => s.track?.kind === 'video');
        const stats = (timestamp, framesEncoded, framesSent, packetsSent, ssrc = 1) =>
            [{id: 'video', type: 'outbound-rtp', kind: 'video', timestamp, framesEncoded, framesSent, packetsSent, ssrc}];
        const check = () => send({type: 'encoded'});
        const expect = async (dropped, ...samples) => {
            video.getStats = async () => samples.shift();
            if ((await check()).dropped !== dropped || samples.length) throw Error();
            out.encoderChecks = (out.encoderChecks || 0) + 1;
        };
        await expect(false, stats(1, 1, 1, 5), stats(2, 2, 1, 9), stats(3, 2, 2, 10));
        await expect(false, stats(1, 1, undefined, 5), stats(2, 1, undefined, 6),
            stats(3, 2, undefined, 6), stats(4, 2, undefined, 7));
        await expect(true, stats(1, 2, 2), stats(2, 1, 3));
        await expect(true, stats(1, 2, 2), stats(2, 3, 3, 5, 2));
        await expect(true, stats(2, 2, 2), stats(1, 3, 3));
        await expect(true, stats(1, 1, 1, 5), stats(2, 2, undefined, 9));
        await expect(true, []);

        video.getStats = async () => stats(1, 1, 1);
        const began = now(), stalled = check();
        await microphone(silence);
        await picture(moved);
        await event({type: 'response.cancel'});
        if (now() - began > 1000) return stop('blocked_control');
        if (!(await stalled).dropped || now() - began < 2000 || !cancelled) return stop('stale_encoder');
        await microphone(silence);

        const late = Promise.withResolvers();
        video.getStats = () => late.promise;
        const waiting = check();
        await send({type: 'suspend', paused: true});
        if (!(await waiting).dropped || !(await check()).dropped) return stop('paused_encoder');
        await send({type: 'suspend', paused: false});
        late.reject();
        if (!(await check()).dropped) return stop('old_track');
        await picture(moved);
        await expect(false, stats(1, 1, 1), stats(2, 2, 2));
        video.getStats = () => new Promise(() => {});
        check().then(() => stop('ack_after_stop'));
        post({type: 'stop'});
        await wait(50);
        stop();
    }

    // Keep the actual RTCPeerConnection, generator and audio writer. A
    // single native sender waits for each ACK and may catch up at twice
    // real time after launching an app. It must not flood the encoder.
    async function checkAudio() {
        const write = WritableStreamDefaultWriter.prototype.write;
        const audio = sender.getSenders().find(s => s.track?.kind === 'audio').track;
        let previous = -Infinity, count = 0;
        const samples = pcm.padEnd(1280 * 24, '\0');
        WritableStreamDefaultWriter.prototype.write = function(frame) {
            if (!(frame instanceof AudioData)) return write.call(this, frame);
            if (test === 'audio-stall') return new Promise(() => {});
            if (test === 'audio-stop') return write.call(this, frame);
            const bytes = new Uint8Array(1280);
            frame.copyTo(bytes, {planeIndex: 0});
            if (frame.numberOfFrames !== 640 || frame.timestamp < previous + 39999 ||
                String.fromCharCode(...bytes) !== samples.slice(count * 1280, (count + 1) * 1280))
                return stop('audio_corrupted');
            previous = frame.timestamp;
            count++;
            return write.call(this, frame);
        };
        const submit = n => microphone(btoa(samples.slice(n * 1280, (n + 1) * 1280)));
        if (test === 'audio-stall') {
            await submit(0);
            return stop('stalled_ack');
        }
        if (test === 'audio-stop') {
            let accepted = false;
            microphone(btoa(samples.slice(0, 6400))).then(() => accepted = true);
            // A 200 ms block must not block control, and ending the peer
            // must retire its pending acknowledgement.
            await event({type: 'response.cancel'});
            if (accepted) return stop('blocked_control');
            post({type: 'stop'});
            await wait(175);
            if (accepted || !out.closed || audio.readyState !== 'ended') return stop('late_audio_ack');
            out.stopDuringPacing = true;
            return stop();
        }
        const start = now();
        for (let index = 0; index < 24; ++index) {
            await submit(index);
            if (sender.connectionState !== 'connected' || audio.readyState !== 'live')
                return stop('lost_track');
            await wait(20);
        }
        out.pacedMs = now() - start;
        out.audioBlocks = count;
        if (count !== 24 || out.pacedMs < 800 || out.pacedMs > 2200 || acks.size)
            return stop('audio_pacing');
        await event({type: 'response.cancel'});
        stop();
    }

    async function receive(e) {
        // An invalid response can arrive as three back-to-back events.
        // Preserve the first failure instead of replacing its diagnosis.
        if (fresh && (stopped || out.error)) return;
        if (fresh && (e.type !== 'session.updated' || out.readyMs != null)) return fresh.receive(e);
        if (duplex && out.readyMs != null) {
            if (e.type === 'test.barrier') delivered = e.event_id;
            return;
        }
        switch (e.type) {
        case 'session.created':
            await event({type: 'session.update', session: {
                modalities: duplex ? ['text', 'audio'] : ['text'], turn_detection: {type: 'server_vad'},
                instructions: '只调用一次 propose_steps。根据语音和最后画面，用 point 圈出目标。value 为目标完整英文数字标签，shape 为 circle，x、y 为中心坐标，左上 0,0，右下 1000,1000。',
                tools: [{type: 'function', function: {name: 'propose_steps',
                    parameters: {type: 'object', required: ['steps'], properties: {steps: {
                        type: 'array', minItems: 1, maxItems: 1, items: {type: 'object',
                            required: ['action', 'value', 'shape', 'x', 'y'], properties: {
                                action: {type: 'string', enum: ['point']}, value: {type: 'string'},
                                shape: {type: 'string', enum: ['circle']},
                                x: {type: 'integer'}, y: {type: 'integer'}
                            }}
                    }}}
                }}]
            }});
            if (test === 'early') await microphone(silence);
            if (test === 'early_pixels') await picture(initial);
            break;
        case 'session.updated':
            if (out.readyMs != null) return stop('duplicate_ack');
            out.readyMs = now();
            if (test === 'encoder') return encoder().catch(() => stop('encoder_check'));
            if (test.startsWith('audio-')) return checkAudio().catch(() => stop('audio_check'));
            if (test === 'playback') return playback().catch(() => stop('playback_gate'));
            if (test === 'bad_pixels') return picture(initial);
            if (test === 'backlog') {
                // Two back-to-back 200 ms blocks exceed the 320 ms limit.
                for (let i = 0; i < 2; ++i) microphone(btoa('\0'.repeat(6400)));
                return;
            }
            stream().catch(() => stop('source_error'));
            frames().catch(() => stop('source_error'));
            break;
        case 'input_audio_buffer.speech_started': out.vadStartMs = now(); break;
        case 'input_audio_buffer.speech_stopped': out.vadStopMs = now(); break;
        case 'error': return stop('provider_error');
        case 'response.created':
            if (!clipAt || response || !e.response?.id) return stop('unbound_response');
            response = e.response.id;
            break;
        case 'response.function_call_arguments.done':
            if (call || !response || e.response_id !== response || !e.call_id || e.name !== 'propose_steps' ||
                typeof e.arguments !== 'string' || e.arguments.length > 4096) return stop('unbound_call');
            out.toolMs = now();
            call = e;
            break;
        case 'response.done': {
            const end = e.response, calls = end?.output?.filter(i => i.type !== 'message');
            if (!call || end.id !== response || end.status !== 'completed' || calls?.length !== 1 ||
                calls[0].type !== 'function_call' || calls[0].status !== 'completed' ||
                calls[0].name !== call.name || calls[0].call_id !== call.call_id ||
                calls[0].arguments !== call.arguments) return stop('unconfirmed_call');
            const {steps} = JSON.parse(call.arguments);
            const step = steps?.[0];
            if (!Array.isArray(steps) || steps.length !== 1 || step?.action !== 'point' || step.shape !== 'circle' ||
                !Number.isInteger(step.x) || !Number.isInteger(step.y)) return stop('unexpected_step');
            out.exactLabel = step.value === label;
            out.currentPosition = Math.abs(step.x - 500) <= 250 && Math.abs(step.y - (finalBottom ? 750 : 250)) <= 125;
            if (live) out.endToToolMs = Math.round(out.toolMs - clipAt);
            final = true;
            if (!out.exactLabel || !out.currentPosition) return stop('missed_target');
            if (live) return stop();
            await interrupt();
        }
        }
    }

    async function hostPacket(packet) {
        switch (packet.type) {
        case 'ready': return post({type: 'start', playback: duplex});
        case 'offer': {
            const answer = await (live ? exchangeOffer(packet.sdp) : localAnswer(packet.sdp));
            if (answer.error) return stop(answer.error);
            return post({type: 'answer', sdp: answer.sdp});
        }
        case 'ack':
            if (!acks.has(packet.id)) return stop('bad_ack');
            acks.get(packet.id).resolve(packet);
            acks.delete(packet.id);
            break;
        case 'event': return receive(JSON.parse(packet.json));
        case 'failed':
            out.closed = sender?.connectionState === 'closed';
            const reason = {missing: 'configuration_timeout', early: 'media_before_ready',
                            early_pixels: 'media_before_ready', bad_pixels: 'pixels',
                            backlog: 'audio_backlog', 'audio-stall': 'audio_writer_stalled', disconnect: 'channel_closed',
                            unavailable: 'audio_output_unavailable'}[test];
            if (reason && packet.reason === reason && out.closed &&
                    (out.readyMs != null || !sender.getSenders().some(s => s.track))) return stop();
            return stop(packet.reason);
        case 'stopped': out.closed = true; break;
        }
    }
    // In native mode .NET owns the entire sender, including pacing, session
    // configuration, tool matching, receipt and stop. Only SDP stays local.
    async function bridge() {
        const target = {label, y: finalBottom ? 750 : 250};
        const pending = [task ? {wav, task} : {wav, initial, moved, ...target}];
        if (returning) pending[0].followup = {wav: followup, image: moved, ...target};
        const barriers = new Set();
        let bytes = 0;
        host.postMessage = packet => {
            if (packet.type === 'failed') return stop(packet.reason);
            if (packet.type === 'stopped') out.closed = true;
            if (packet.type === 'ack') out.acks = (out.acks || 0) + 1;
            if (packet.type === 'ack' && barriers.delete(packet.id) && !packet.dropped)
                out.encoderBarriers = (out.encoderBarriers || 0) + 1;
            pending.push(packet);
        };
        while (!stopped) {
            const closing = out.closed;
            const commands = await nativeSync(pending.splice(0));
            if (closing && returning && !(out.desktopRestored && out.newSpeechMs && out.restoredPlayback && out.summary))
                return stop('missing_followup');
            if (closing && task) return stop(out.taskDone ? null : 'missing_terminal_receipt');
            if (closing) return stop(out.summary ? null : 'missing_summary');
            for (const command of commands) {
                if (command.type === 'exchange') pending.push(await localAnswer(command.sdp));
                else {
                    if (command.type === 'encoded') barriers.add(command.id);
                    if (command.type === 'audio' && !clipAt && (bytes += atob(command.pcm).length) >= pcm.length)
                        clipAt = now();
                    post(command);
                }
            }
            await wait(5);
        }
    }
    async function outboundStats() {
        const stats = await sender.getStats();
        for (const r of stats.values()) {
            if (r.type !== 'outbound-rtp' || !r.packetsSent) continue;
            if (r.kind === 'audio') out.sentAudioPackets = r.packetsSent;
            if (r.kind === 'video') out.encodedFrames = r.framesEncoded;
            const codec = stats.get(r.codecId)?.mimeType;
            if (/^(audio|video)\/[a-z0-9-]{1,24}$/i.test(codec)) out[r.kind + 'Codec'] = codec;
        }
        if (!(out.sentAudioPackets > 0 && out.encodedFrames >= 2)) out.error = 'no_outbound_media';
        if (out.audioCodec?.toLowerCase() !== 'audio/opus') out.error = 'unexpected_audio_codec';
        if (!live) {
            const h264 = RTCRtpSender.getCapabilities('video').codecs.some(c => c.mimeType.toLowerCase() === 'video/h264');
            const expected = test === 'vp8' || !h264 ? 'video/vp8' : 'video/h264';
            if (out.videoCodec?.toLowerCase() !== expected) out.error = 'unexpected_video_codec';
        }
    }
    if (native) bridge().catch(() => stop('native_bridge'));
    else host.postMessage = packet => { hostPacket(packet).catch(() => stop('host_error')); };
    window.probeResult = result.promise.then(async () => {
        stopped = true;
        clearTimeout(timer);
        clearInterval(sampler);
        if (fresh) fresh.close();
        if ((fresh || ['media', 'vp8', 'pixels'].includes(test)) && sender && !out.error) await outboundStats();
        if (live && fresh && sender && out.error) {
            const prior = out.error;
            try { await outboundStats(); } catch { /* peer already retired */ }
            out.error = prior;
        }
        if (fresh && remote) await inboundStats();
        if (!native || out.error) post({type: 'stop'});
        if (raw) {
            pixels(initial, ++id);
            if (mappings.size || !(out.released >= 2)) out.error ||= 'mapping_leak';
        }
        if (!out.closed || sender?.connectionState !== 'closed' ||
            sender.getSenders().some(s => s.track?.readyState === 'live') ||
            speaker && speaker.state !== 'closed') out.error ||= 'cleanup';
        remote?.close();
        await meter.close();
        out.pass = !out.error;
        return out;
    });
}
