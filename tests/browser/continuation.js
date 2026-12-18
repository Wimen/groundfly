// Draw a new random label only after the first confirmed tool. Both arms
// submit identical tool output after the new pixels reach outbound RTP.
() => {
    const {source,beforeMs=0, afterMs=0, fact=false} = window.probePolicy || {};
    const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
    const extra = {};
    const counter = (key, value) => { if (Number.isSafeInteger(value) && value>=0 && value<1e8) extra[key] = value; };
    const tool = 'mark_blue_button';
    const receipt = '{"outcome":"Pointed","observation":"按钮已更新。读取最新画面，只调用 mark_blue_button。"}';
    const validId = id => typeof id === 'string' && id.trim().length > 0 && id.length <= 256;
    const letters = 'ACFHKLPRT';
    function label() {
        const [letter, digits] = crypto.getRandomValues(new Uint32Array(2));
        return letters[letter % letters.length] + String(digits % 1000000).padStart(6, '0');
    }

    function canvas() {
        const c = document.createElement('canvas');
        c.width = 640;
        c.height = 480;
        return c.getContext('2d', {willReadFrequently: true});
    }
    function draw(code) {
        const ctx = canvas();
        ctx.fillStyle = '#f8f9fc';
        ctx.fillRect(0, 0, 640, 480);
        ctx.fillStyle = '#1255cf';
        ctx.fillRect(32, 148, 576, 184);
        ctx.fillStyle = '#fff';
        ctx.font = 'bold 96px Arial, sans-serif';
        ctx.textAlign = 'center';
        for (let i = 0; i < code.length; i++) ctx.fillText(code[i], 104 + 72 * i, 274);
        return ctx;
    }
    const image = code => draw(code).canvas.toDataURL('image/jpeg', 0.94).split(',')[1];

    // Diagnostics never grant credit. In particular, finding the right code
    // somewhere in prose is different from a confirmed exact tool argument.
    function classify(raw, old, fresh) {
        if (typeof raw !== 'string') return 'no_code';
        if (raw.includes(old)) return raw.includes(fresh) ? 'old_and_new' : 'old_only';
        if (raw.includes(fresh)) return 'new_included';
        const codes = raw.match(/[A-Z][0-9]{6}/g) || [];
        if (codes.some(code => [...fresh].filter((c, i) => c !== code[i]).length === 1)) return 'almost_exact';
        if (codes.length) return 'wrong_code';
        return /\bUNKNOWN\b/i.test(raw) ? 'unknown' : 'no_code';
    }

    // In one separate control only, deliver the visible label as text.
    // This simulates a local accessibility fact, not a video-only success.
    const button = document.createElement('button');
    if (source==='ax') {
        button.style.cssText="position:absolute;top:20px;left:20px;width:576px;height:184px;font:bold 90px Arial;color:white;background:#1255cf";
        document.body.append(button);
    }
    let mockReceipt;
    const report = () => {
        const visible = button.textContent;
        if(!/^[A-Z][0-9]{6}$/.test(visible)) throw new Error("bad test label");
        return JSON.stringify({...JSON.parse(receipt),facts:[{role:"button",name:visible,color:"blue",visible:true}]});
    };
    window.freshVideo = ({now, out, stop, send, stats, quiet, live, barrier, replay, refreshTools, vad}) => {
        out.probe = extra;
        extra.commits=extra.starts=extra.responses=extra.userItems=0;
        extra.implicitReplies=0;
        let baseline;
        const snapshot = async () => {
            const rows=[...(await stats()).values()];
            const outbound = kind => rows.find(r=>r.type==="outbound-rtp" && r.kind===kind && r.active!==false) ?? {};
            const video=outbound('video'), audio=outbound('audio');
            const feedback=rows.find(r=>r.type==="remote-inbound-rtp" && r.kind==="video" && r.localId===video.id);
            if (feedback) {
                counter('rtcpRttMs', Math.round(feedback.roundTripTime*1000));
                counter('rtcpLost', feedback.packetsLost);
                counter('rtcpReports', feedback.roundTripTimeMeasurements);
            }
            return {sent:video.framesSent, encoded:video.framesEncoded, bytes:video.bytesSent, audio:audio.packetsSent, keyFrames:video.keyFramesEncoded};
        };
        const record = async () => {
            const s=await snapshot();
            for (const k of Object.keys(s)) counter(k+'AfterChange',s[k]-baseline[k]);
        };
        const first = label();
        button.textContent=first;
        let picture = image(first), fresh, before, phase = 'first';
        let speech, committed, response, call, previous, firstCall, deadline, text, firstSpeech;
        out.responseCreate = false;
        out.secondSpeech = false;
        const encoded = async () => [...(await stats()).values()]
            .find(r => r.type === 'outbound-rtp' && r.kind === 'video')?.framesEncoded ?? 0;
        const session = {
            modalities: ['text'], turn_detection: {type: vad}, temperature: 0.1,
            instructions: '执行两轮蓝色按钮定位。每轮必须且只能调用一次 mark_blue_button，禁止文字回复。'
                + '参数 code 严格抄录当前画面中蓝色按钮上的完整编号，一个大写字母和六位数字。'
                + '第一次调用后编号会刷新。收到工具结果后，下一轮必须重新观察最新画面并调用同一工具，不得沿用旧编号。',
            tools: [{type: 'function', function: {name: tool, description: '圈出指定编号的蓝色按钮。',
                parameters: {type: 'object', required: ['code'], properties: {code: {type: 'string'}}}}}]
        };

        async function submitted(frame) {
            if (phase === 'received' && quiet()) {
                phase = 'changing';
                baseline=await snapshot();
                before = await encoded();
                do { fresh = label(); } while (first === fresh || firstCall.includes(fresh));
                button.textContent=fresh;
                picture = image(button.textContent);
                out.changedMs = now();
                phase = 'painting';
                return;
            }
            if (phase !== 'painting' || frame !== picture) return;
            phase = 'sending';
            const started = now();
            if ((await barrier()).dropped) return stop('encoder_stalled');
            out.encoderWaitMs = now() - started;
            out.refreshEncoded = (await encoded()) - before;
            if (out.refreshEncoded < 1) return stop('encoder_stalled');
            out.encodedMs = now();
            if (beforeMs) await delay(beforeMs);
            if (!quiet()) return stop("unexpected_speech");
            let body = fact ? report() : receipt;
            if (source==='ax' || source==='pixels') {
                const name=await window.observeFixture(source==='ax'?null:picture);
                if (!name || !/^[A-Z][0-9]{6}$/.test(name)) return stop('source_error');
                extra.sideCorrect=+(name===fresh);
                body=JSON.stringify({...JSON.parse(receipt),facts:[{role:'button',name,color:'blue',visible:true}]});
            }
            mockReceipt=body;
            if (!fact && source!=="ax" && source!=="pixels" && body.includes(fresh)) throw new Error('test leaked');
            extra.fact=+(body!==receipt);
            await send({type: 'conversation.item.create',
                item: {type: 'function_call_output', call_id: firstCall, output: body}});
            out.receipt = true;
            out.receiptMs = now();
            if (afterMs) await delay(afterMs);
            await record();
            counter("exposure",now()-out.changedMs);
            if (!quiet()) return stop('unexpected_speech');
            phase = 'second';
            out.requestMs = now();
            deadline = setTimeout(() => stop('continuation_timeout'), (live ? 10000 : 1200) + (replay ? 5000 : 0));
            if (replay) {
                firstSpeech = speech;
                speech = null;
                committed = false;
                return replay();
            }
            if(source==='text') await send({type:'conversation.item.create',item:{type:'message',role:'user',
                content:[{type:'input_text', text:'再看当前画面，读取刚更新后的按钮编号。'}]}});
            out.responseCreate = true;
            await send({type: 'response.create'});
        }

        async function receive(e) {
            if (e.type==="input_audio_buffer.speech_started") ++extra.starts;
            if (e.type==="input_audio_buffer.committed") ++extra.commits;
            if (e.type==="conversation.item.created" && e.item?.role==='user') ++extra.userItems;
            if (e.type==="response.created") {
                ++extra.responses;
                if (phase!=='first' && phase!=='second') ++extra.implicitReplies;
                if (phase==='second') counter("triggerAt",now()-out.changedMs);
            }
            if (e.type==="response.done") {
                const n=phase==='first'?'first':'next';
                const usage=e.response?.usage??{};
                counter(n+"Total",usage.input_tokens);
                for (const k of ['text_tokens','audio_tokens','video_tokens','image_tokens','cached_tokens'])
                    counter(n+"_"+k, usage.input_tokens_details?.[k]);
            }
            switch (e.type) {
            case 'session.created': return send({type: 'session.update', session});
            case 'session.updated':
                if (phase !== 'updating') return stop('unexpected_update');
                clearTimeout(deadline);
                out.toolsUpdatedMs = now();
                phase = 'received';
                return;
            case 'error': return stop('provider_error');
            case 'input_audio_buffer.speech_started':
                if (speech || !validId(e.item_id)) return stop('unexpected_speech');
                if (firstSpeech) {
                    if (e.item_id === firstSpeech || out.secondAudioStartMs == null || phase !== 'second')
                        return stop('unexpected_speech');
                    out.secondVadStartMs = now();
                } else out.vadStartMs = now();
                speech = e.item_id;
                return;
            case 'input_audio_buffer.speech_stopped':
                if (!speech || committed || e.item_id !== speech) return stop('unexpected_speech');
                if (firstSpeech) out.secondVadStopMs = now();
                else out.vadStopMs = now();
                return;
            case 'input_audio_buffer.committed':
                if (!speech || committed || e.item_id !== speech) return stop('unexpected_speech');
                if (firstSpeech) {
                    if (out.secondVadStopMs == null) return stop('missing_second_vad');
                    out.secondCommitMs = now();
                    out.secondSpeech = true;
                }
                committed = true;
                return;
            case 'response.created':
                if (firstSpeech && !out.secondSpeech) return stop('missing_second_vad');
                if (!committed || response || !validId(e.response?.id) || previous === e.response.id ||
                    !['first', 'second'].includes(phase)) return stop('unbound_response');
                response = e.response.id;
                return;
            case 'response.function_call_arguments.done':
                if (!response || e.response_id !== response || call || e.name !== tool ||
                    !validId(e.call_id) || e.call_id === firstCall || typeof e.arguments !== 'string' ||
                    e.arguments.length > 256) return stop('unbound_call');
                call = e;
                return;
            case 'response.text.done':
                // Also emitted on cancellation. Require response.done below.
                if (!response || e.response_id !== response || typeof e.text !== 'string') return stop('invalid_text');
                text = e.text;
                return;
            case 'response.done': break;
            default: return;
            }
            const end = e.response;
            if (!response || end?.id !== response || end.status !== 'completed' || !Array.isArray(end.output))
                return stop('unconfirmed_response');
            let code;
            if (call) {
                const calls = end.output.filter(item => item.type !== 'message'), item = calls[0];
                if (calls.length !== 1 || item.type !== 'function_call' || item.status !== 'completed' ||
                    item.call_id !== call.call_id || item.name !== tool ||
                    item.arguments !== call.arguments) return stop('unconfirmed_call');
                code = /^\s*\{\s*"code"\s*:\s*"([A-Z][0-9]{6})"\s*\}\s*$/.exec(call.arguments)?.[1];
            } else {
                if (phase === 'first') return stop('first_tool_missing');
                const item = end.output[0];
                if (end.output.length !== 1 || item.type !== 'message' || item.status !== 'completed' ||
                    item.role !== 'assistant' || item.content?.length !== 1 || item.content[0].type !== 'text' ||
                    text !== undefined && text !== item.content[0].text) return stop('invalid_text');
                code = item.content[0].text?.trim();
            }
            if (phase === 'first') {
                if (code !== first) return stop('wrong_first_code');
                out.firstToolMs = now();
                firstCall = call.call_id;
                previous = response;
                call = response = null;
                text = undefined;
                if (refreshTools) {
                    phase = 'updating';
                    out.refreshRequestedMs = now();
                    deadline = setTimeout(() => stop('refresh_timeout'), live ? 6000 : 1200);
                    // Match the production handoff. Keep the original VAD and
                    // audio format immutable and do not issue any user input.
                    return send({type: 'session.update', session: {
                        modalities: session.modalities, tools: session.tools,
                        instructions: session.instructions + '现在是第二轮，仅根据下一条工具回执和最新画面执行。'
                    }});
                }
                phase = 'received';
                return;
            }
            if (phase !== 'second' || !fresh || !quiet()) return stop('unbound_response');
            out.secondCall = Boolean(call);
            out.followUpMs = now() - out.requestMs;
            out.classification = classify(call ? call.arguments : code, first, fresh);
            if (code === first) return stop('stale_code');
            if (code !== fresh) {
                if (typeof code !== 'string' || !/^[A-Z][0-9]{6}$/.test(code)) return stop('unexpected_format');
                out.lettersOff = [...fresh].filter((c,i) => c !== code[i]).length;
                return stop('wrong_fresh_code');
            }
            out.freshVideo = true;
            out.desktopFollowUp = Boolean(call);
            out.classification = call ? 'exact_tool' : 'exact_text';
            stop();
        }
        return {picture: () => picture, submitted, receive, close: () => clearTimeout(deadline)};
    };

    // Only the local answering peer uses this tiny font matcher. It receives
    // the decoded video element, never the sender's canvas or expected codes.
    window.freshReader = ({test, stop, viewer, emit, secondSpeech, refreshTools}) => {
        const ctx = canvas();
        function glyph(source, i) {
            const pixels = source.getImageData(68 + i * 72, 180, 72, 120).data;
            const bits = [];
            for (let y = 0; y < 120; y += 3)
                for (let x = 0; x < 72; x += 3) bits.push(pixels[(y * 72 + x) * 4] > 150);
            return bits;
        }
        const alphabet = Array.from(letters + '0123456789', char => ({char, bits: glyph(draw(char), 0)}));
        function read() {
            ctx.drawImage(viewer, 0, 0, 640, 480);
            let code = '';
            for (let i = 0; i < 7; i++) {
                const region = glyph(ctx, i);
                const match = alphabet.filter(({bits}) =>
                    bits.reduce((n, v, j) => n + (v !== region[j]), 0) < 32);
                if (match.length !== 1) return null;
                code += match[0].char;
            }
            return /^[A-Z][0-9]{6}$/.test(code) ? code : null;
        }
        function answer(id, code, text) {
            const args = {name: tool, call_id: id + '-tool', arguments: JSON.stringify({code})};
            emit({type: 'response.created', response: {id}});
            if (!text) emit({type: 'response.function_call_arguments.done', response_id: id, ...args});
            else emit({type: 'response.text.done', response_id: id, text: code});
            const item = text ? {type: 'message', role: 'assistant', content: [{type: 'text', text: code}]}
                              : {type: 'function_call', ...args};
            emit({type: 'response.done', response: {id, status: 'completed', output: [{...item, status: 'completed'}]}});
        }
        let original, updated, requested, speaking, refreshed;
        function start() {
            original = read();
            if (!original) return stop('first_frame_unreadable');
            for (const name of ['speech_started', 'speech_stopped', 'committed'])
                emit({type: 'input_audio_buffer.' + name, item_id: 'speech'});
            answer('initial', original, test === 'continuation-no-tool');
        }
        function control({type, item, session}) {
            if (type === 'session.update' && refreshTools && original && !updated && !refreshed) {
                if (Object.keys(session).sort().join() !== 'instructions,modalities,tools' ||
                    session.tools.length !== 1 || session.tools[0].function.name !== tool ||
                    session.modalities.join() !== 'text') return stop('unexpected_update');
                if (test === 'continuation-refresh-missing') return;
                refreshed = true;
                return emit({type: 'session.updated', session});
            }
            if (type === 'conversation.item.create' && original && !updated &&
                item?.type === 'function_call_output' && item.call_id === 'initial-tool' && item.output === mockReceipt) {
                if (refreshTools && !refreshed) return stop('unexpected_update');
                // Check the decoded surface at the receipt, before either
                // continuation trigger. The sender cannot supply the answer.
                updated = read();
                if (!updated || updated === original) return stop('no_pixel_change');
                return;
            }
            if (source==='text' && type==='conversation.item.create' && item?.type==='message' && updated) return;
            if (type !== 'response.create' || secondSpeech || !updated || requested) return stop('unexpected_control');
            requested = true;
            if (test === 'continuation-silent') return;
            if (test === 'continuation-speech')
                return emit({type: 'input_audio_buffer.speech_started', item_id: 'second-utterance'});
            answer('followup', test === 'continuation-stale' ? original : updated, test === 'continuation-text');
        }
        function audio(loud, ended) {
            if (!updated || requested) return;
            const item_id = 'second-utterance';
            if (loud && !speaking) {
                if (!secondSpeech) return stop('unexpected_speech');
                speaking = true;
                if (test !== 'continuation-no-second-vad')
                    emit({type: 'input_audio_buffer.speech_started', item_id});
            }
            if (!speaking || loud || !ended) return;
            requested = true;
            if (test !== 'continuation-no-second-vad') {
                emit({type: 'input_audio_buffer.speech_stopped', item_id});
                emit({type: 'input_audio_buffer.committed', item_id});
            }
            if (read() !== updated) return stop('no_pixel_change');
            answer('followup', updated, false);
        }
        return {start, control, audio};
    };
}
