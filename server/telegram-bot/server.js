import { createServer, createTelegram, pollUpdates, RateLimit } from './bot.js';

const { BOT_TOKEN: token, LINK_SECRET: secret, PORT = '4000', HOSTNAME: host = '127.0.0.1', DISABLE_POLL } = process.env;
if (!token || !secret || secret.length < 32) {
  console.error('Thiếu BOT_TOKEN hoặc LINK_SECRET (ít nhất 32 ký tự).');
  process.exit(1);
}

const telegram = createTelegram({ token });
const status = { polling: !DISABLE_POLL, lastPoll: Date.now() };
const stop = new AbortController();
const server = createServer({ telegram, secret, status });

server.listen(Number(PORT), host, () => console.log(`Đang nghe ${host}:${PORT}`));
if (status.polling) pollUpdates({ telegram, secret, replyLimit: new RateLimit(5) }, status, stop.signal);

for (const signal of ['SIGTERM', 'SIGINT']) {
  process.on(signal, () => {
    stop.abort();
    server.close(() => process.exit(0));
    setTimeout(() => process.exit(0), 5000).unref();
  });
}
