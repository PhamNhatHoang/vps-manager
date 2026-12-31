// Máy chủ của @vps_cloudsun_bot:
//  - khách nhắn cho bot -> bot trả lời mã liên kết;
//  - VPS Manager gửi sự kiện kèm mã liên kết -> bot chuyển thành tin nhắn cho khách.
// Không cần cơ sở dữ liệu: mã liên kết tự chứa chat ID và phần xác thực.

import { createHmac, timingSafeEqual } from 'node:crypto';
import http from 'node:http';
import net from 'node:net';

// Từ VPS tới Telegram mất khoảng 0,2 giây; mặc định của Node (0,5 giây) quá sát, mạng hơi chậm là lỗi
net.setDefaultAutoSelectFamilyAttemptTimeout(5000);

const BASE32 = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'; // không có 0, 1, 8 nên khó đọc nhầm khi gõ tay
const SITE = 'cloudsun.vn';
const LINE = '━━━━━━━━━━━━━━━━━━';

// ---- Mã liên kết: <chat ID>-<8 ký tự xác thực> ----

function checkPart(chatId, secret) {
  const digest = createHmac('sha256', secret).update(`vps-link:${chatId}`).digest();
  let text = '';
  for (let i = 0; i < 8; i++) text += BASE32[digest[i] & 31];
  return text;
}

export const makeCode = (chatId, secret) => `${chatId}-${checkPart(chatId, secret)}`;

/** Trả về chat ID nếu mã đúng, ngược lại null. Chat ID âm là nhóm. */
export function readCode(code, secret) {
  const match = /^(-?\d{1,19})-([A-Z2-7]{8})$/.exec(String(code ?? '').replace(/\s/g, '').toUpperCase());
  if (!match) return null;
  return timingSafeEqual(Buffer.from(match[2]), Buffer.from(checkPart(match[1], secret))) ? match[1] : null;
}

// ---- Giới hạn tần suất, đếm theo từng phút ----

export class RateLimit {
  constructor(max, windowMs = 60_000) {
    this.max = max;
    this.counts = new Map();
    this.timer = setInterval(() => this.counts.clear(), windowMs);
    this.timer.unref();
  }
  /** Số lần đã dùng trong phút này, tính cả lần này. */
  hit(key) {
    const count = (this.counts.get(key) ?? 0) + 1;
    this.counts.set(key, count);
    return count;
  }
  isOver(key) { return (this.counts.get(key) ?? 0) >= this.max; }
}

// ---- Nội dung tin nhắn ----

const escape = (text) => text.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');

const welcomeText = (code) => [
  '👋 <b>Bot cảnh báo đăng nhập VPS</b>',
  '',
  'Mã liên kết của bạn (chạm để chép):',
  `<code>${code}</code>`,
  '',
  'Mở VPS Manager, vào trang <b>Bảo mật</b>, dán mã vào thẻ <b>Cảnh báo Telegram</b> rồi bấm <b>Liên kết</b>.',
  'Mã này dùng được cho nhiều VPS. Đừng gửi mã cho người khác.'
].join('\n');

const EVENTS = {
  linked: (e) => ['✅ <b>ĐÃ LIÊN KẾT VPS</b>', `🌐 IP VPS: <code>${e.vpsIp}</code>`, LINE,
    'Bạn sẽ nhận tin mỗi khi có người đăng nhập hoặc đăng nhập sai vào VPS này.'],
  test: (e) => ['🔵 <b>THÔNG BÁO TEST KẾT NỐI</b>', `🌐 IP VPS: <code>${e.vpsIp}</code>`, LINE,
    `${SITE} - Cảm ơn Quý khách đã sử dụng dịch vụ.`],
  login_ok: (e) => ['🟢 <b>ĐĂNG NHẬP THÀNH CÔNG</b>', ...loginLines(e, `Thành công${e.action ? `: ${e.action}` : ''}`)],
  login_fail: (e) => ['🔴 <b>CẢNH BÁO ĐĂNG NHẬP THẤT BẠI</b>', ...loginLines(e, 'Thất bại')],
  ip_blocked: (e) => ['⛔ <b>ĐÃ TỰ ĐỘNG CHẶN IP</b>', `🌐 IP VPS: <code>${e.vpsIp}</code>`, LINE,
    `👤 IP bị chặn: <code>${e.loginIp || 'không rõ'}</code>`, `📌 Lý do: ${e.action || 'dò mật khẩu'}`,
    `🕒 Thời gian: <code>${e.time}</code>`, LINE, 'Bạn không cần làm gì thêm. Gỡ chặn trong VPS Manager, trang Bảo mật.']
};

const loginLines = (e, status) => [
  `🌐 IP VPS: <code>${e.vpsIp}</code>`, LINE,
  `👤 IP đăng nhập: <code>${e.loginIp || 'không rõ'}</code>`,
  `📌 Trạng thái: ${status}`,
  `🕒 Thời gian: <code>${e.time}</code>`, LINE,
  'Nếu Quý khách không phải người thực hiện', 'Vui lòng kiểm tra lại VPS để đảm bảo an toàn.', LINE,
  `${SITE} - Cảm ơn Quý khách đã sử dụng dịch vụ.`
];

/** Chỉ nhận các trường có định dạng cho phép, để không ai dùng bot gửi nội dung tùy ý. */
function parseEvent(body) {
  if (!body || typeof body !== 'object' || !Object.hasOwn(EVENTS, body.type)) return null;
  const ip = (v) => typeof v === 'string' && /^[\w.:%-]{1,64}$/.test(v) ? escape(v) : '';
  const action = typeof body.action === 'string' ? escape(body.action.replace(/[\r\n]+/g, ' ').trim().slice(0, 60)) : '';
  const time = typeof body.time === 'string' && /^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d$/.test(body.time) ? body.time : '';
  const event = { type: body.type, vpsIp: ip(body.vpsIp), loginIp: ip(body.loginIp), action, time };
  if (!event.vpsIp || (!['linked', 'test'].includes(event.type) && !event.time)) return null;
  return event;
}

// ---- Telegram ----

export function createTelegram({ token, api = 'https://api.telegram.org' }) {
  async function call(method, params, timeoutMs = 10_000) {
    const response = await fetch(`${api}/bot${token}/${method}`, {
      method: 'POST',
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify(params),
      signal: AbortSignal.timeout(timeoutMs)
    });
    return response.json();
  }

  /** @returns 'ok' | 'not_started' | 'busy' | 'telegram_error' */
  async function send(chatId, text, retry = true) {
    let result;
    try {
      result = await call('sendMessage', { chat_id: chatId, text, parse_mode: 'HTML', link_preview_options: { is_disabled: true } });
    } catch (error) {
      const code = error.cause?.code ?? error.name;
      // Chỉ thử lại khi chắc chắn chưa kết nối được, để không gửi trùng tin
      if (retry && ['UND_ERR_CONNECT_TIMEOUT', 'ECONNREFUSED', 'ETIMEDOUT', 'EAI_AGAIN'].includes(code)) {
        await new Promise((r) => setTimeout(r, 1000));
        return send(chatId, text, false);
      }
      console.error(`Không gửi được tin tới Telegram: ${code}`);
      return 'telegram_error';
    }
    if (result.ok) return 'ok';
    if (result.error_code === 429) {
      const wait = result.parameters?.retry_after ?? 60;
      if (!retry || wait > 5) return 'busy';
      await new Promise((r) => setTimeout(r, wait * 1000));
      return send(chatId, text, false);
    }
    // 403: khách chặn bot; 400 "chat not found": khách chưa bấm Start
    if (result.error_code === 403 || /chat not found/i.test(result.description ?? '')) return 'not_started';
    console.error(`Telegram từ chối tin nhắn: ${result.error_code} ${result.description}`);
    return 'telegram_error';
  }

  return { call, send };
}

// ---- Trả lời khách nhắn tin cho bot ----

export async function replyTo(message, { telegram, secret, replyLimit }) {
  const chat = message?.chat;
  if (!chat || message.from?.is_bot) return;
  // Trong nhóm chỉ trả lời khi được gọi bằng lệnh, tránh làm phiền
  if (chat.type !== 'private' && !/^\/(start|ma)\b/.test(message.text ?? '')) return;
  if (chat.type === 'channel' || replyLimit.hit(chat.id) > replyLimit.max) return;
  await telegram.send(chat.id, welcomeText(makeCode(chat.id, secret)));
}

/** Nhận tin nhắn bằng long polling. status.lastPoll dùng cho kiểm tra sức khỏe. */
export async function pollUpdates(context, status, signal) {
  let offset = 0;
  while (!signal.aborted) {
    try {
      const result = await context.telegram.call('getUpdates', { offset, timeout: 25, allowed_updates: ['message'] }, 35_000);
      if (!result.ok) throw new Error(`${result.error_code} ${result.description}`);
      status.lastPoll = Date.now();
      for (const update of result.result) {
        offset = update.update_id + 1;
        await replyTo(update.message, context);
      }
    } catch (error) {
      if (signal.aborted) return;
      console.error(`Không đọc được tin nhắn mới: ${error.cause?.code ?? error.message}`);
      await new Promise((r) => setTimeout(r, 3000));
    }
  }
}

// ---- API cho VPS Manager ----

const HTTP_STATUS = { ok: 200, bad_request: 400, bad_code: 401, not_started: 409, busy: 429, telegram_error: 502 };

async function readJson(request) {
  const chunks = [];
  let size = 0;
  for await (const chunk of request) {
    size += chunk.length;
    if (size > 4096) return null;
    chunks.push(chunk);
  }
  try { return JSON.parse(Buffer.concat(chunks).toString('utf8')); } catch { return null; }
}

export function createServer({ telegram, secret, status }) {
  const perIp = new RateLimit(240);
  const badCodes = new RateLimit(20);
  // Đếm riêng từng loại: dò mật khẩu dồn dập không được làm mất tin "đăng nhập thành công"
  const perChat = new RateLimit(20);

  async function handleEvent(request, ip) {
    if (perIp.hit(ip) > perIp.max || badCodes.isOver(ip)) return 'busy';
    const body = await readJson(request);
    if (!body) return 'bad_request';
    const chatId = readCode(body.code, secret);
    if (!chatId) {
      badCodes.hit(ip);
      return 'bad_code';
    }
    const event = parseEvent(body);
    if (!event) return 'bad_request';

    const used = perChat.hit(`${chatId}:${event.type}`);
    if (used > perChat.max) {
      if (used === perChat.max + 1) {
        await telegram.send(chatId, `⚠️ VPS <code>${event.vpsIp}</code> có quá nhiều sự kiện cùng loại trong một phút nên bot tạm bớt tin. Xem đầy đủ trong VPS Manager.`);
      }
      return 'busy';
    }
    return telegram.send(chatId, EVENTS[event.type](event).join('\n'));
  }

  return http.createServer({ requestTimeout: 15_000 }, async (request, response) => {
    const reply = (code, body) => {
      response.writeHead(code, { 'content-type': 'application/json', 'cache-control': 'no-store' });
      response.end(JSON.stringify(body));
    };
    try {
      if (request.method === 'GET' && request.url === '/api/health') {
        const healthy = !status.polling || Date.now() - status.lastPoll < 120_000;
        return reply(healthy ? 200 : 503, { ok: healthy });
      }
      if (request.method === 'POST' && request.url === '/v1/events') {
        // Chỉ nginx trên cùng máy gọi được vào đây, X-Real-IP do nginx đặt
        const result = await handleEvent(request, request.headers['x-real-ip'] ?? request.socket.remoteAddress);
        return reply(HTTP_STATUS[result], { result });
      }
      reply(404, { result: 'not_found' });
    } catch (error) {
      console.error(`Lỗi xử lý yêu cầu: ${error.message}`);
      if (!response.headersSent) reply(500, { result: 'server_error' });
    }
  });
}
