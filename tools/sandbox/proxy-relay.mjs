// 沙盒测试用的代理中转（主机上运行，由 sandbox-test.ps1 -HostProxy 启动）。
// 沙盒访问不到主机的 127.0.0.1，这里在主机上开一个端口，把沙盒发来的连接原样转给主机代理（HTTP 代理，含 CONNECT）。
// 只接受来自 vEthernet 虚拟网卡同网段的连接（沙盒），局域网里的其他机器连不进来。
// 沙盒关掉后自动退出（每 30 秒看一次沙盒进程；启动后 10 分钟内一直没看到沙盒也退出）。
// 用法：node proxy-relay.mjs <目标 host:port> <监听端口>
import net from 'node:net';
import os from 'node:os';
import { execFileSync } from 'node:child_process';

const [targetArg, portArg] = process.argv.slice(2);
const [targetHost, targetPort] = (targetArg || '127.0.0.1:7890').split(':');
const listenPort = Number(portArg || 18790);

function toInt(ip) { return ip.split('.').reduce((n, part) => (n << 8) + Number(part), 0) >>> 0; }

// 来源是否在某块 vEthernet 网卡的网段里（每次连接都重新取，沙盒的网卡可能是后来才出现的）
function fromSandbox(address) {
    const ip = String(address || '').replace(/^::ffff:/, '');
    if (!/^\d+\.\d+\.\d+\.\d+$/.test(ip)) return false;
    for (const [name, list] of Object.entries(os.networkInterfaces())) {
        if (!/^vEthernet/i.test(name)) continue;
        for (const item of list || []) {
            if (item.family !== 'IPv4' && item.family !== 4) continue;
            const bits = Number(String(item.cidr || '').split('/')[1] || 32);
            const mask = bits === 0 ? 0 : (~0 << (32 - bits)) >>> 0;
            if (((toInt(ip) & mask) >>> 0) === ((toInt(item.address) & mask) >>> 0)) return true;
        }
    }
    return false;
}

const server = net.createServer(client => {
    if (!fromSandbox(client.remoteAddress)) { client.destroy(); return; }
    const upstream = net.connect(Number(targetPort), targetHost);
    client.pipe(upstream).pipe(client);
    const close = () => { client.destroy(); upstream.destroy(); };
    client.on('error', close); upstream.on('error', close);
});
server.on('error', error => { console.error('代理中转启动失败：' + error.message); process.exit(1); });
server.listen(listenPort, '0.0.0.0', () => console.log(`代理中转：0.0.0.0:${listenPort} → ${targetHost}:${targetPort}（只接受 vEthernet 网段）`));

function sandboxRunning() {
    try { return /WindowsSandbox/i.test(execFileSync('tasklist', ['/FO', 'CSV', '/NH'], { encoding: 'utf8', windowsHide: true })); } catch { return true; }
}
let seen = false;
const started = Date.now();
setInterval(() => {
    const running = sandboxRunning();
    if (running) seen = true;
    if ((seen && !running) || (!seen && Date.now() - started > 10 * 60 * 1000)) process.exit(0);
}, 30 * 1000);
