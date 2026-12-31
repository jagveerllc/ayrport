// @ts-check
// Stands in for the AI model of Studio (compose.e2e.yaml), for tests only. It answers what the backend's `openai` provider
// asks: the same plan, the same first version and the same change every time, or nothing when the request says "Break off".
import http from 'node:http';

const list = { title: 'High tide', description: 'A page that waits for the sea.', language: 'en', action: 'play', categories: ['game'] };

/** @type {Record<string, object>} */
const answers = {
  work_plan: {
    ...list,
    plan: { about: 'You press a button, and the tide comes in.', parts: [{ name: 'The shore', text: 'One button and one line of text.' }] },
    question: 'When does it take place?', answers: ['By day', 'At night'], note: 'One button is enough to begin with.',
  },
  work_files: {
    list: { ...list, color: '#0b3954', layout: 'any', howTo: 'Press the button.', uses: [], boards: [], previews: [] },
    files: [{
      path: 'index.html',
      lines: ['<!doctype html>', '<html lang="en">', '  <meta charset="utf-8" />', '  <title>High tide</title>', '  <h1>High tide</h1>',
        '  <button>Let it in</button>', '</html>'],
    }],
    route: '- Press “Let it in”.', note: 'A shore with one button.',
  },
  work_edits: { edits: [{ path: 'index.html', find: ['  <h1>High tide</h1>'], replace: ['  <h1>Low tide</h1>'] }], note: 'The tide is out now.' },
};

http.createServer((request, response) => {
  /** @param {number} status @param {object} body */
  const send = (status, body) => response.writeHead(status, { 'Content-Type': 'application/json' }).end(JSON.stringify(body));
  if (request.method === 'GET') return void send(200, {});
  /** @type {Buffer[]} */
  const parts = [];
  request.on('data', (part) => parts.push(part)).on('end', () => {
    const { model, messages, response_format } = JSON.parse(Buffer.concat(parts).toString());
    const answer = answers[response_format?.json_schema?.name];
    if (!answer || JSON.stringify(messages).includes('Break off')) return send(400, { error: { message: 'No.', type: 'invalid_request_error' } });
    send(200, {
      id: 'answer', object: 'chat.completion', created: 0, model,
      choices: [{ index: 0, message: { role: 'assistant', content: JSON.stringify(answer) }, finish_reason: 'stop' }],
      usage: { prompt_tokens: 1000, completion_tokens: 200, total_tokens: 1200 },
    });
  });
}).listen(8080);
