import type {
  ControlActionResult,
  CpuTuningState,
  DeviceControlState,
  FanCurveActionResult,
  FanCurveConfig,
  FanCurveRuntimeStatus,
  PanelStatus,
  ProfileApplyResult,
  RgbColor,
  SceneProfile,
  TelemetrySnapshot,
  TelemetryStreamPacket,
  TuningActionResult,
  TuningState
} from './types';

const TOKEN_STORAGE_KEY = 'jiaolong_panel_token';

export function getSavedToken(): string | null {
  try {
    return sessionStorage.getItem(TOKEN_STORAGE_KEY);
  } catch {
    return null;
  }
}

export function saveToken(token: string | null): void {
  try {
    if (token) {
      sessionStorage.setItem(TOKEN_STORAGE_KEY, token);
    } else {
      sessionStorage.removeItem(TOKEN_STORAGE_KEY);
    }
  } catch {
    // Ignore storage errors in restricted contexts.
  }
}

async function fetchJson<T>(url: string, init?: RequestInit): Promise<T> {
  const token = getSavedToken();
  const headers = new Headers(init?.headers);
  if (init?.body && !headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json');
  }
  if (token) {
    headers.set('X-Panel-Token', token);
  }

  const res = await fetch(url, { ...init, headers });
  const data = (await res.json()) as T & { message?: string };
  if (!res.ok) {
    throw new Error(data.message || `请求失败 (${res.status})`);
  }
  return data;
}

export const api = {
  getStatus: () => fetchJson<PanelStatus>('/api/status'),
  getTelemetry: () => fetchJson<TelemetrySnapshot>('/api/telemetry'),
  getControlState: () => fetchJson<DeviceControlState>('/api/control/state'),
  unlock: (pin: string) =>
    fetchJson<{ success: boolean; token: string | null; writeUnlocked: boolean; message: string }>(
      '/api/auth/unlock',
      { method: 'POST', body: JSON.stringify({ pin }) }
    ),
  lock: () =>
    fetchJson<{ success: boolean; writeUnlocked: boolean; message: string }>('/api/auth/lock', {
      method: 'POST'
    }),
  setPerformanceMode: (mode: 'quiet' | 'balance' | 'performance') =>
    fetchJson<ControlActionResult>('/api/control/performance-mode', {
      method: 'POST',
      body: JSON.stringify({ mode })
    }),
  setMaxFan: (enabled: boolean) =>
    fetchJson<ControlActionResult>('/api/control/max-fan', {
      method: 'POST',
      body: JSON.stringify({ enabled })
    }),
  setLogoLight: (enabled: boolean) =>
    fetchJson<ControlActionResult>('/api/control/logo-light', {
      method: 'POST',
      body: JSON.stringify({ enabled })
    }),
  setKeyboard: (payload: {
    mode?: 'off' | 'cyclic' | 'fixed';
    brightness?: number;
    color?: RgbColor;
  }) =>
    fetchJson<ControlActionResult>('/api/control/keyboard', {
      method: 'POST',
      body: JSON.stringify(payload)
    }),
  setLocks: (payload: { fnLock?: boolean; tpLock?: boolean }) =>
    fetchJson<ControlActionResult>('/api/control/locks', {
      method: 'POST',
      body: JSON.stringify(payload)
    }),
  setGpuMode: (mode: 'hybrid' | 'discrete') =>
    fetchJson<ControlActionResult>('/api/control/gpu-mode', {
      method: 'POST',
      body: JSON.stringify({ mode })
    }),

  // Phase 2: Fan curve
  getFanCurve: () => fetchJson<FanCurveRuntimeStatus>('/api/fancurve'),
  updateFanCurve: (config: FanCurveConfig) =>
    fetchJson<FanCurveActionResult>('/api/fancurve', {
      method: 'POST',
      body: JSON.stringify(config)
    }),
  importFanCurveFromAppInfo: () =>
    fetchJson<FanCurveActionResult>('/api/fancurve/import-appinfo', {
      method: 'POST'
    }),

  // Phase 2: CPU & GPU tuning
  getTuning: () => fetchJson<TuningState>('/api/tuning'),
  applyCpuTuning: (payload: Partial<CpuTuningState>) =>
    fetchJson<TuningActionResult>('/api/tuning/cpu', {
      method: 'POST',
      body: JSON.stringify(payload)
    }),
  applyGpuTuning: (payload: { coreOffsetMhz?: number; memoryOffsetMhz?: number; maxClockMhz?: number }) =>
    fetchJson<TuningActionResult>('/api/tuning/gpu', {
      method: 'POST',
      body: JSON.stringify(payload)
    }),
  disableGpuPowerLimit: () =>
    fetchJson<TuningActionResult>('/api/tuning/gpu-power-unlock', {
      method: 'POST',
      body: JSON.stringify({ confirmDangerous: true })
    }),
  resetTuningDefaults: () =>
    fetchJson<TuningActionResult>('/api/tuning/reset-defaults', {
      method: 'POST'
    }),

  // Phase 2: Profiles
  getProfiles: () => fetchJson<SceneProfile[]>('/api/profiles'),
  saveProfile: (name: string, description?: string) =>
    fetchJson<{ success: boolean; message: string; profile: SceneProfile }>('/api/profiles', {
      method: 'POST',
      body: JSON.stringify({ name, description })
    }),
  applyProfile: (id: string) =>
    fetchJson<ProfileApplyResult>(`/api/profiles/${encodeURIComponent(id)}/apply`, {
      method: 'POST'
    }),
  deleteProfile: (id: string) =>
    fetchJson<{ success: boolean; message: string }>(`/api/profiles/${encodeURIComponent(id)}`, {
      method: 'DELETE'
    })
};

export function connectTelemetrySocket(
  onPacket: (packet: TelemetryStreamPacket) => void,
  onStatusChange: (connected: boolean) => void
): () => void {
  let ws: WebSocket | null = null;
  let closedByCaller = false;
  let reconnectTimer: number | null = null;
  let watchdogTimer: number | null = null;
  let lastMessageAt = 0;

  const clearTimers = () => {
    if (reconnectTimer !== null) {
      window.clearTimeout(reconnectTimer);
      reconnectTimer = null;
    }
    if (watchdogTimer !== null) {
      window.clearInterval(watchdogTimer);
      watchdogTimer = null;
    }
  };

  const scheduleReconnect = () => {
    if (closedByCaller || reconnectTimer !== null) return;
    reconnectTimer = window.setTimeout(() => {
      reconnectTimer = null;
      connect();
    }, 1500);
  };

  const connect = () => {
    if (closedByCaller) return;
    clearTimers();

    const protocol = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
    const wsUrl = `${protocol}//${window.location.host}/ws/telemetry`;
    const socket = new WebSocket(wsUrl);
    ws = socket;

    socket.onopen = () => {
      if (ws !== socket) return;
      lastMessageAt = Date.now();
      onStatusChange(true);
      watchdogTimer = window.setInterval(() => {
        if (ws !== socket || closedByCaller) return;
        if (Date.now() - lastMessageAt > 5000) {
          onStatusChange(false);
          socket.close();
        }
      }, 2000);
    };

    socket.onmessage = (event) => {
      if (ws !== socket) return;
      lastMessageAt = Date.now();
      try {
        const packet = JSON.parse(event.data as string) as TelemetryStreamPacket;
        if (packet && packet.telemetry) {
          onPacket(packet);
        }
      } catch {
        // Ignore malformed packets.
      }
    };

    socket.onclose = () => {
      if (ws !== socket) return;
      if (watchdogTimer !== null) {
        window.clearInterval(watchdogTimer);
        watchdogTimer = null;
      }
      onStatusChange(false);
      scheduleReconnect();
    };

    socket.onerror = () => {
      if (ws !== socket) return;
      socket.close();
    };
  };

  const handleReconnectHint = () => {
    if (closedByCaller) return;
    const stale = Date.now() - lastMessageAt > 2500;
    if (!ws || ws.readyState !== WebSocket.OPEN || stale) {
      try {
        ws?.close();
      } catch {
        // Ignore close errors.
      }
      connect();
    }
  };

  const handleVisibilityChange = () => {
    if (document.visibilityState === 'visible') {
      handleReconnectHint();
    }
  };

  document.addEventListener('visibilitychange', handleVisibilityChange);
  window.addEventListener('online', handleReconnectHint);
  connect();

  return () => {
    closedByCaller = true;
    document.removeEventListener('visibilitychange', handleVisibilityChange);
    window.removeEventListener('online', handleReconnectHint);
    clearTimers();
    ws?.close();
  };
}
