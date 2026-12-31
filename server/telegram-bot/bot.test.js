import assert from 'node:assert/strict';
import http from 'node:http';
import { after, before, beforeEach, test } from 'node:test';
import { createServer, createTelegram, makeCode, pollUpdates, RateLimit, readCode } from './bot.js';

const secret = 'x'.repeat(40);
let fake, api, server, url, sent, answer, updates;
const listen = (s) => new Promise((r) => s.listen(0, '127.0.0.1', () => r(`http://127.0.0.1:${s.address().port}`)));

before(async () => {
  fake = http.createServer(async (req, res) => {
    let body = ''; for await (const c of req) body += c;
    if (req.url.endsWith('/getUpdates')) {
      await new Promise((r) => setTimeout(r, 20));
      const { offset } = JSON.parse(body);
      return res.end(JSON.stringify({ ok: true, result: updates.filter((u) => u.update_id >= offset) }));
    }
    sent.push(JSON.parse(body)); res.end(JSON.stringify(answer(sent.length)));
  });
  api = await listen(fake);
});
beforeEach(async () => {
  server?.close(); sent = []; updates = []; answer = () => ({ ok: true });
  server = createServer({ telegram: createTelegram({ token: 'T', api }), secret, status: { polling: false } });
  url = await listen(server);
});
after(() => { server.close(); fake.close(); fake.closeAllConnections(); });

const login = { type: 'login_ok', vpsIp: '1.2.3.4', loginIp: '5.6.7.8', action: 'Mở phiên (RDP)', time: '2026-12-31 10:00:00' };
const post = async (body, ip = '9.9.9.9') => {
  const r = await fetch(`${url}/v1/events`, { method: 'POST', headers: { 'x-real-ip': ip }, body: typeof body === 'string' ? body : JSON.stringify(body) });
  return [r.status, (await r.json()).result];
};

test('mã liên kết', () => {
  const code = makeCode(123456789, secret);
  assert.match(code, /^123456789-[A-Z2-7]{8}$/);
  assert.equal(readCode(code, secret), '123456789');
  assert.equal(readCode(` ${code.toLowerCase()}\n`, secret), '123456789');
  assert.equal(readCode(makeCode(-100123, secret), secret), '-100123');
  assert.equal(readCode(code.replace('123456789', '123456780'), secret), null);
  assert.equal(readCode(code, 'y'.repeat(40)), null);
  for (const bad of ['', null, '123456789', '123-', {}, 'a'.repeat(5000)]) assert.equal(readCode(bad, secret), null);
});

test('gửi đúng người, nội dung được làm sạch', async () => {
  assert.deepEqual(await post({ code: makeCode(42, secret), ...login, action: '<b>x</b> & y' }), [200, 'ok']);
  assert.equal(sent[0].chat_id, '42');
  assert.match(sent[0].text, /5\.6\.7\.8/);
  assert.match(sent[0].text, /&lt;b&gt;x/);
  for (const type of ['linked', 'test', 'login_fail', 'ip_blocked']) assert.equal((await post({ code: makeCode(42, secret), ...login, type }))[0], 200);
});

test('từ chối mã sai và dữ liệu lạ', async () => {
  const code = makeCode(42, secret);
  assert.deepEqual(await post({ code: '42-AAAAAAAA', ...login }), [401, 'bad_code']);
  for (const body of ['{', '[]', 'null', 'x'.repeat(9000), { code, type: 'toString', vpsIp: '1.1.1.1' }, { code, ...login, vpsIp: 'xem http://lua-dao' }, { code, ...login, time: 'x' }]) {
    assert.ok([400, 401].includes((await post(body))[0]), JSON.stringify(body).slice(0, 50));
  }
  assert.equal(sent.length, 0);
});

test('dò mã bị chặn theo IP, IP khác không ảnh hưởng', async () => {
  for (let i = 0; i < 20; i++) await post({ code: '42-AAAAAAAA', ...login }, '6.6.6.6');
  assert.equal((await post({ code: makeCode(42, secret), ...login }, '6.6.6.6'))[0], 429);
  assert.equal((await post({ code: makeCode(42, secret), ...login }, '7.7.7.7'))[0], 200);
});

test('dồn dập tin thất bại không làm mất tin thành công', async () => {
  const code = makeCode(42, secret);
  for (let i = 0; i < 30; i++) await post({ code, ...login, type: 'login_fail' });
  assert.equal(sent.length, 21); // 20 tin + 1 thông báo bớt tin
  assert.equal((await post({ code, ...login }))[0], 200);
});

test('lỗi từ Telegram', async () => {
  const body = { code: makeCode(42, secret), ...login };
  answer = () => ({ ok: false, error_code: 400, description: 'Bad Request: chat not found' });
  assert.deepEqual(await post(body), [409, 'not_started']);
  answer = () => ({ ok: false, error_code: 403, description: 'Forbidden: bot was blocked by the user' });
  assert.deepEqual(await post(body), [409, 'not_started']);
  sent = []; answer = (n) => n === 1 ? { ok: false, error_code: 429, parameters: { retry_after: 1 } } : { ok: true };
  assert.deepEqual(await post(body), [200, 'ok']);
  answer = () => ({ ok: false, error_code: 429, parameters: { retry_after: 60 } });
  assert.deepEqual(await post(body), [429, 'busy']);
});

test('chưa kết nối được Telegram thì thử lại', async () => {
  const spare = http.createServer((req, res) => { req.resume(); res.end('{"ok":true}'); });
  const address = await listen(spare);
  const port = spare.address().port;
  await new Promise((r) => spare.close(r));
  const telegram = createTelegram({ token: 'T', api: address });
  assert.equal(await telegram.send(1, 'x'), 'telegram_error');
  setTimeout(() => spare.listen(port, '127.0.0.1'), 300);
  assert.equal(await telegram.send(1, 'x'), 'ok');
  spare.close(); spare.closeAllConnections();
});

test('bot trả lời mã liên kết', async () => {
  const msg = (id, type, text, more = {}) => ({ update_id: id, message: { chat: { id: type === 'private' ? id : -id, type }, from: { is_bot: false }, text, ...more } });
  updates = [msg(1, 'private', '/start'), msg(2, 'private', 'xin chào'), msg(3, 'supergroup', 'nói chuyện'), msg(4, 'supergroup', '/ma@vps_cloudsun_bot'), { update_id: 5 }];
  const stop = new AbortController();
  const loop = pollUpdates({ telegram: createTelegram({ token: 'T', api }), secret, replyLimit: new RateLimit(5) }, {}, stop.signal);
  await new Promise((r) => setTimeout(r, 400)); stop.abort(); await loop;
  assert.deepEqual(sent.map((m) => m.chat_id), [1, 2, -4]);
  assert.equal(readCode(/<code>(.*?)<\/code>/.exec(sent[2].text)[1], secret), '-4');
});

test('sức khỏe và đường dẫn lạ', async () => {
  assert.equal((await fetch(`${url}/api/health`)).status, 200);
  assert.equal((await fetch(`${url}/`)).status, 404);
});
