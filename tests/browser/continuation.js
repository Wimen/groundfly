// A model can pass this check only by reading pixels shown AFTER the tool
// receipt. The new label does not exist when instructions or receipt are sent.
() => {
    const tool = 'mark_blue_button';
    const receipt = '{"outcome":"Pointed"}';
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

    window.freshVideo = ({now, out, stop, send, stats, quiet, live, barrier}) => {
        const first = label();
        let picture = image(first), fresh, before, phase = 'first';
        let speech, committed, response, call, previous, firstCall, deadline, text;
        const encoded = async () => [...(await stats()).values()]
            .find(r => r.type === 'outbound-rtp' && r.kind === 'video')?.framesEncoded ?? 0;
        const session = {
            modalities: ['text'], turn_detection: {type: 'semantic_vad'}, temperature: 0.1,
            instructions: '按语音请求标记蓝色按钮。第一次只调用 mark_blue_button，code 为当前按钮上完整的一个大写字母和六位数字。'
                + '工具成功后按钮编号会刷新。续答时请重新看最新画面，用同一工具标记新编号。若无法再次调用工具，只输出新编号。'
                + '不要重复旧编号，不要猜测，若看不清请只回答 UNKNOWN。',
            tools: [{type: 'function', function: {name: tool, description: '圈出指定编号的蓝色按钮。',
                parameters: {type: 'object', required: ['code'], properties: {code: {type: 'string'}}}}}]
        };

        async function submitted(frame) {
            if (phase === 'received' && quiet()) {
                phase = 'changing';
                before = await encoded();
                do { fresh = label(); } while (first === fresh || firstCall.includes(fresh));
                picture = image(fresh);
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
            phase = 'second';
            out.requestMs = now();
            deadline = setTimeout(() => stop('continuation_timeout'), live ? 10000 : 1200);
            await send({type: 'response.create'});
        }

        async function receive(e) {
            switch (e.type) {
            case 'session.created': return send({type: 'session.update', session});
            case 'error': return stop('provider_error');
            case 'input_audio_buffer.speech_started':
                if (speech || !validId(e.item_id)) return stop('unexpected_speech');
                speech = e.item_id;
                out.vadStartMs = now();
                return;
            case 'input_audio_buffer.speech_stopped':
                if (!speech || e.item_id !== speech) return stop('unexpected_speech');
                out.vadStopMs = now();
                return;
            case 'input_audio_buffer.committed':
                if (!speech || committed || e.item_id !== speech) return stop('unexpected_speech');
                committed = true;
                return;
            case 'response.created':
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
                phase = 'receipt';
                await send({type: 'conversation.item.create',
                    item: {type: 'function_call_output', call_id: firstCall, output: receipt}});
                out.receipt = true;
                phase = 'received';
                return;
            }
            if (phase !== 'second' || !fresh || !quiet()) return stop('unbound_response');
            if (code === first) return stop('stale_code');
            if (code !== fresh) return stop('wrong_fresh_code');
            out.freshVideo = true;
            out.desktopFollowUp = Boolean(call);
            out.followUpMs = now() - out.requestMs;
            stop();
        }
        return {picture: () => picture, submitted, receive, close: () => clearTimeout(deadline)};
    };

    // Only the local answering peer uses this tiny font matcher. It receives
    // the decoded video element, never the sender's canvas or expected codes.
    window.freshReader = ({test, stop, viewer, emit}) => {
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
        let original, received, requested;
        function start() {
            original = read();
            if (!original) return stop('first_frame_unreadable');
            for (const name of ['speech_started', 'speech_stopped', 'committed'])
                emit({type: 'input_audio_buffer.' + name, item_id: 'speech'});
            answer('initial', original, test === 'continuation-no-tool');
        }
        function control({type, item}) {
            if (type === 'conversation.item.create' && original && !received &&
                item?.type === 'function_call_output' && item.call_id === 'initial-tool' && item.output === receipt) {
                received = true;
                return;
            }
            if (type !== 'response.create' || !received || requested) return stop('unexpected_control');
            requested = true;
            const updated = read();
            if (!updated || updated === original) return stop('no_pixel_change');
            if (test === 'continuation-silent') return;
            if (test === 'continuation-speech')
                return emit({type: 'input_audio_buffer.speech_started', item_id: 'second-utterance'});
            answer('followup', test === 'continuation-stale' ? original : updated, test === 'continuation-text');
        }
        return {start, control};
    };
}
