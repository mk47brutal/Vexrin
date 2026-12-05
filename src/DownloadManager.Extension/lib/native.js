// Versioned JSON protocol over Native Messaging. See DownloadManager.Core/Ipc/IpcProtocol.cs.
export const HOST_NAME = 'com.fetchly.nativehost';
export const PROTOCOL_VERSION = 1;

// The native host may have to start the Vexrin app first (up to 12 s waiting for its pipe, then up to 20 s for the
// reply). The extension must outwait that, otherwise it reports a failure while the app goes on to accept the
// download, and the browser would download the same file a second time.
export const DEFAULT_TIMEOUT_MS = 20000;
export const COMMAND_TIMEOUT_MS = Object.freeze({ add_download: 45000, ping: 8000 });
export const COMMANDS = Object.freeze([
  'ping', 'get_status', 'add_download', 'pause_download', 'resume_download',
  'cancel_download', 'get_recent_downloads', 'open_downloads_folder',
]);

let counter = 0;
export function buildRequest(command, payload = {}) {
  if (!COMMANDS.includes(command)) throw new Error(`Unknown command: ${command}`);
  counter = (counter + 1) % 1_000_000;
  return { v: PROTOCOL_VERSION, id: `${Date.now().toString(36)}-${counter}`, command, payload };
}

export function classifyNativeError(err) {
  const message = String(err?.message ?? err ?? 'Unknown error');
  if (/not found/i.test(message)) {
    return { code: 'host_not_installed', message: 'The Vexrin native host is not installed or not registered for this browser.' };
  }
  if (/forbidden/i.test(message)) {
    return { code: 'host_not_allowed', message: 'The native host does not allow this extension ID. Reinstall Vexrin or run scripts\\register-native-host.ps1.' };
  }
  if (/exited|disconnected|closed|error when communicating/i.test(message)) {
    return { code: 'host_exited', message: 'The native host exited unexpectedly.' };
  }
  return { code: 'native_error', message };
}

function defaultSend(request) {
  return globalThis.chrome.runtime.sendNativeMessage(HOST_NAME, request);
}

/**
 * Sends one command. Always resolves to { ok:true, data } or { ok:false, error:{code,message} }.
 * `send` is injectable for tests.
 */
export async function sendCommand(command, payload = {}, { timeoutMs, send = defaultSend } = {}) {
  timeoutMs ??= COMMAND_TIMEOUT_MS[command] ?? DEFAULT_TIMEOUT_MS;
  const request = buildRequest(command, payload);
  let timer;
  try {
    const response = await Promise.race([
      Promise.resolve(send(request)),
      new Promise((_, reject) => { timer = setTimeout(() => reject(new Error('timeout')), timeoutMs); }),
    ]);

    if (!response || typeof response !== 'object' || response.v !== PROTOCOL_VERSION) {
      return { ok: false, error: { code: 'bad_response', message: 'The native host sent an unexpected reply.' } };
    }
    if (response.ok) return { ok: true, data: response.data ?? {} };
    const e = response.error ?? {};
    return { ok: false, error: { code: String(e.code ?? 'error'), message: String(e.message ?? 'The request failed.') } };
  } catch (err) {
    if (String(err?.message) === 'timeout') {
      return { ok: false, error: { code: 'timeout', message: 'The native host did not answer in time.' } };
    }
    return { ok: false, error: classifyNativeError(err) };
  } finally {
    clearTimeout(timer);
  }
}

/** Short human text for an error code, for popups and notifications. */
export function describeError(error) {
  switch (error?.code) {
    case 'host_not_installed': return 'Native host not installed. Reinstall Vexrin (or run register-native-host.ps1), then restart the browser.';
    case 'host_not_allowed': return 'This extension is not allowed by the native host. Reinstall Vexrin or run scripts\\register-native-host.ps1.';
    case 'app_unavailable': return 'The Vexrin app is not running.';
    case 'license_required': return error?.message ?? 'Your Vexrin trial has ended. Open Vexrin and activate a license.';
    case 'timeout': return 'Vexrin did not respond in time.';
    default: return error?.message ?? 'Something went wrong.';
  }
}
