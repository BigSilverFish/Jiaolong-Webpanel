import { useCallback, useEffect, useRef, useState } from 'react';
import { api, connectTelemetrySocket, saveToken } from './api';
import { ControlDeck } from './components/ControlDeck';
import { FanCurveEditor } from './components/FanCurveEditor';
import {
  ConnectGuideDialog,
  DangerConfirmDialog,
  GpuConfirmDialog,
  PinUnlockDialog,
  type DangerConfirmSpec
} from './components/Modals';
import { ProfilesPanel } from './components/ProfilesPanel';
import { TelemetryDeck, type TelemetryHistory } from './components/TelemetryDeck';
import { TuningDeck } from './components/TuningDeck';
import type {
  DeviceControlState,
  FanCurveRuntimeStatus,
  PanelStatus,
  RgbColor,
  SceneProfile,
  TelemetrySnapshot,
  TuningState
} from './types';

declare global {
  interface Window {
    JiaoLongNative?: {
      setConnectionState?: (connected: boolean) => void;
    };
  }
}

const MAX_HISTORY = 60;

type TabId = 'basic' | 'fancurve' | 'tuning' | 'profiles';

const TABS: { id: TabId; label: string }[] = [
  { id: 'basic', label: '基础控制' },
  { id: 'fancurve', label: '风扇曲线' },
  { id: 'tuning', label: '超频调校' },
  { id: 'profiles', label: '场景预设' }
];

const INITIAL_STATE: DeviceControlState = {
  performanceMode: 'balance',
  maxFan: false,
  logoLight: false,
  keyboardMode: 'fixed',
  keyboardBrightness: 2,
  keyboardColor: { r: 0, g: 229, b: 255 },
  fnLock: false,
  tpLock: false,
  gpuMode: 'hybrid',
  acType: 'unknown',
  pendingRebootForGpuMode: false,
  wmiAvailable: false,
  lastError: null
};

const INITIAL_FAN_CURVE: FanCurveRuntimeStatus = {
  config: {
    enabled: false,
    sensorSource: 'max',
    hysteresisC: 2,
    emergencyTempC: 95,
    points: [
      { tempC: 40, rpm: 2200 },
      { tempC: 50, rpm: 2500 },
      { tempC: 60, rpm: 3000 },
      { tempC: 70, rpm: 3600 },
      { tempC: 78, rpm: 4300 },
      { tempC: 85, rpm: 5100 },
      { tempC: 92, rpm: 5800 }
    ]
  },
  activeTempC: 0,
  targetRpm: 0,
  watchdogTriggered: false,
  lastAppliedAtMs: 0,
  lastError: null
};

const INITIAL_TUNING: TuningState = {
  cpu: {
    shortPowerWatts: 65,
    longPowerWatts: 55,
    tempWallC: 95,
    curveOptimizerAllCore: 0,
    turboBoostEnabled: true,
    maxCpuClockMhz: 0,
    powerOverlay: 'balanced'
  },
  gpu: {
    coreOffsetMhz: 0,
    memoryOffsetMhz: 0,
    maxClockMhz: 0,
    powerLimitDisabled: false
  },
  nvApiAvailable: false,
  smuAvailable: false,
  lastError: null
};

function appendHistory(prev: number[], next: number): number[] {
  const updated = [...prev, next];
  return updated.length > MAX_HISTORY ? updated.slice(updated.length - MAX_HISTORY) : updated;
}

export function App() {
  const [status, setStatus] = useState<PanelStatus | null>(null);
  const [telemetry, setTelemetry] = useState<TelemetrySnapshot | null>(null);
  const [controlState, setControlState] = useState<DeviceControlState>(INITIAL_STATE);
  const [fanCurveStatus, setFanCurveStatus] = useState<FanCurveRuntimeStatus>(INITIAL_FAN_CURVE);
  const [tuningState, setTuningState] = useState<TuningState>(INITIAL_TUNING);
  const [profiles, setProfiles] = useState<SceneProfile[]>([]);

  const [activeTab, setActiveTab] = useState<TabId>('basic');
  const [writeUnlocked, setWriteUnlocked] = useState(false);
  const [wsConnected, setWsConnected] = useState(false);
  const [busy, setBusy] = useState(false);
  const [toast, setToast] = useState<{ text: string; kind: 'ok' | 'err' } | null>(null);

  const [pinDialogOpen, setPinDialogOpen] = useState(false);
  const [pinError, setPinError] = useState<string | null>(null);
  const [pendingGpuMode, setPendingGpuMode] = useState<'hybrid' | 'discrete' | null>(null);
  const [dangerSpec, setDangerSpec] = useState<DangerConfirmSpec | null>(null);
  const [connectOpen, setConnectOpen] = useState(false);

  const [wakeLockActive, setWakeLockActive] = useState(false);
  const wakeLockRef = useRef<WakeLockSentinel | null>(null);
  const tabRefs = useRef<Record<TabId, HTMLButtonElement | null>>({
    basic: null,
    fancurve: null,
    tuning: null,
    profiles: null
  });
  const panelRefs = useRef<Record<TabId, HTMLDivElement | null>>({
    basic: null,
    fancurve: null,
    tuning: null,
    profiles: null
  });

  const [history, setHistory] = useState<TelemetryHistory>({
    cpuTemp: [],
    gpuTemp: [],
    cpuFan: [],
    ramPercent: []
  });

  const showToast = useCallback((text: string, kind: 'ok' | 'err' = 'ok') => {
    setToast({ text, kind });
    window.setTimeout(() => {
      setToast((curr) => (curr?.text === text ? null : curr));
    }, 3400);
  }, []);

  const refreshProfiles = useCallback(() => {
    api.getProfiles().then(setProfiles).catch(() => {});
  }, []);

  useEffect(() => {
    api.getStatus()
      .then((res) => {
        setStatus(res);
        setWriteUnlocked(res.writeUnlocked);
      })
      .catch(() => {});

    api.getControlState().then(setControlState).catch(() => {});
    api.getFanCurve().then(setFanCurveStatus).catch(() => {});
    api.getTuning().then(setTuningState).catch(() => {});
    refreshProfiles();

    const disconnect = connectTelemetrySocket(
      (packet) => {
        setTelemetry(packet.telemetry);
        setControlState(packet.deviceState);
        setWriteUnlocked(packet.writeUnlocked);
        if (packet.fanCurveStatus) setFanCurveStatus(packet.fanCurveStatus);
        if (packet.tuningState) setTuningState(packet.tuningState);
        setHistory((prev) => ({
          cpuTemp: appendHistory(prev.cpuTemp, packet.telemetry.cpu.temperatureC),
          gpuTemp: appendHistory(prev.gpuTemp, packet.telemetry.gpu.temperatureC),
          cpuFan: appendHistory(prev.cpuFan, Math.max(0, packet.telemetry.fans.cpuRpm)),
          ramPercent: appendHistory(prev.ramPercent, packet.telemetry.memory.usagePercent)
        }));
      },
      setWsConnected
    );

    return disconnect;
  }, [refreshProfiles]);

  useEffect(() => {
    window.JiaoLongNative?.setConnectionState?.(wsConnected);
  }, [wsConnected]);

  // Sync hidden="until-found" and beforematch find-in-page activation
  useEffect(() => {
    const cleanups: (() => void)[] = [];
    for (const tab of TABS) {
      const panel = panelRefs.current[tab.id];
      if (!panel) continue;
      if (tab.id === activeTab) {
        panel.removeAttribute('hidden');
      } else {
        panel.setAttribute('hidden', 'until-found');
      }
      const onBeforeMatch = () => setActiveTab(tab.id);
      panel.addEventListener('beforematch', onBeforeMatch);
      cleanups.push(() => panel.removeEventListener('beforematch', onBeforeMatch));
    }
    return () => cleanups.forEach((fn) => fn());
  }, [activeTab]);

  const selectTab = (id: TabId) => {
    setActiveTab(id);
    tabRefs.current[id]?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
  };

  const handleTabKeyDown = (e: React.KeyboardEvent, idx: number) => {
    let nextIdx: number | null = null;
    if (e.key === 'ArrowRight') nextIdx = (idx + 1) % TABS.length;
    else if (e.key === 'ArrowLeft') nextIdx = (idx - 1 + TABS.length) % TABS.length;
    else if (e.key === 'Home') nextIdx = 0;
    else if (e.key === 'End') nextIdx = TABS.length - 1;

    if (nextIdx !== null) {
      e.preventDefault();
      const target = TABS[nextIdx].id;
      selectTab(target);
      tabRefs.current[target]?.focus();
    }
  };

  const toggleWakeLock = async () => {
    if (!('wakeLock' in navigator)) {
      showToast('当前局域网 HTTP 环境不支持 Wake Lock，请在平板设置中关闭自动息屏，或使用 USB localhost 直连。', 'err');
      return;
    }

    if (wakeLockRef.current) {
      await wakeLockRef.current.release();
      wakeLockRef.current = null;
      setWakeLockActive(false);
      showToast('已关闭屏幕常亮');
      return;
    }

    try {
      wakeLockRef.current = await navigator.wakeLock.request('screen');
      setWakeLockActive(true);
      wakeLockRef.current.addEventListener('release', () => {
        setWakeLockActive(false);
        wakeLockRef.current = null;
      });
      showToast('已开启副屏防息屏');
    } catch {
      showToast('未能启用防息屏（纯 HTTP 局域网受浏览器安全策略限制，建议走 USB localhost 或关闭系统自动锁屏）。', 'err');
    }
  };

  const handleUnlock = async (pin: string) => {
    setPinError(null);
    try {
      const res = await api.unlock(pin);
      if (res.success && res.token) {
        saveToken(res.token);
        setWriteUnlocked(true);
        setPinDialogOpen(false);
        showToast('控制权限已解锁');
      } else {
        setPinError(res.message || 'PIN 验证失败');
      }
    } catch (err) {
      setPinError(err instanceof Error ? err.message : '验证失败');
    }
  };

  const handleLock = async () => {
    try {
      await api.lock();
      saveToken(null);
      setWriteUnlocked(false);
      showToast('已切换为只读锁定状态');
    } catch (err) {
      showToast(err instanceof Error ? err.message : '锁定失败', 'err');
    }
  };

  const runAction = async <T extends { success: boolean; message: string }>(
    action: () => Promise<T>,
    onSuccess: (res: T) => void
  ) => {
    setBusy(true);
    try {
      const res = await action();
      onSuccess(res);
      showToast(res.message, res.success ? 'ok' : 'err');
    } catch (err) {
      const msg = err instanceof Error ? err.message : '操作执行失败';
      showToast(msg, 'err');
      if (msg.includes('锁定') || msg.includes('令牌')) {
        setWriteUnlocked(false);
        setPinDialogOpen(true);
      }
    } finally {
      setBusy(false);
    }
  };

  const openUnlock = () => {
    setPinError(null);
    setPinDialogOpen(true);
  };

  return (
    <div className="app-shell">
      <header className="top-bar">
        <div className="brand-group">
          <img src="/icon.svg" alt="" className="brand-icon" width={36} height={36} />
          <div>
            <h1>蛟龙平板控制中心</h1>
            <div className="status-pills">
              <span className={`pill ${wsConnected ? 'pill-ok' : 'pill-err'}`}>
                {wsConnected ? '● 实时连接' : '○ 重连中'}
              </span>
              {telemetry?.isMock || status?.mockMode ? (
                <span className="pill pill-warn">MOCK 模拟数据</span>
              ) : (
                <span className={`pill ${controlState.wmiAvailable ? 'pill-ok' : 'pill-warn'}`}>
                  {controlState.wmiAvailable ? 'WMI 已就绪' : 'WMI 未连接'}
                </span>
              )}
              {fanCurveStatus.config.enabled && (
                <span className="pill pill-ok">曲线托管 {fanCurveStatus.targetRpm} RPM</span>
              )}
              {status && !status.isAdministrator && !status.mockMode && (
                <span className="pill pill-warn">非管理员启动</span>
              )}
            </div>
          </div>
        </div>

        <div className="top-actions">
          <button
            type="button"
            className={`btn-secondary ${wakeLockActive ? 'is-toggled' : ''}`}
            onClick={toggleWakeLock}
          >
            {wakeLockActive ? '常亮中' : '防息屏'}
          </button>
          <button type="button" className="btn-secondary" onClick={() => setConnectOpen(true)}>
            扫码 / 连接
          </button>
          {writeUnlocked ? (
            <button type="button" className="btn-primary" onClick={handleLock}>
              已解锁 · 点击锁定
            </button>
          ) : (
            <button type="button" className="btn-primary" onClick={openUnlock}>
              解锁控制
            </button>
          )}
        </div>
      </header>

      {toast && (
        <div className={`toast-bar ${toast.kind === 'err' ? 'toast-err' : 'toast-ok'}`} role="status">
          {toast.text}
        </div>
      )}

      <main className="dashboard-layout">
        <TelemetryDeck telemetry={telemetry} history={history} />

        <section className="control-deck" aria-label="控制台">
          <div
            className="tablist"
            role="tablist"
            aria-label="控制功能分区"
            {...({ focusgroup: 'tablist nomemory' } as Record<string, string>)}
          >
            {TABS.map((tab, idx) => {
              const selected = activeTab === tab.id;
              return (
                <button
                  key={tab.id}
                  ref={(el) => { tabRefs.current[tab.id] = el; }}
                  type="button"
                  role="tab"
                  id={`tab-${tab.id}`}
                  aria-selected={selected}
                  tabIndex={selected ? 0 : -1}
                  {...(selected ? ({ focusgroupstart: '' } as Record<string, string>) : {})}
                  className="tab-btn"
                  onClick={() => selectTab(tab.id)}
                  onKeyDown={(e) => handleTabKeyDown(e, idx)}
                >
                  {tab.label}
                </button>
              );
            })}
          </div>

          <div className="tab-panels-stage">
            <div
              ref={(el) => { panelRefs.current.basic = el; }}
              role="tabpanel"
              aria-labelledby="tab-basic"
              className="tab-panel"
            >
              <ControlDeck
                state={controlState}
                writeUnlocked={writeUnlocked}
                busy={busy}
                onUnlockRequest={openUnlock}
                onPerformanceMode={(mode) =>
                  runAction(() => api.setPerformanceMode(mode), (r) => setControlState(r.state))
                }
                onMaxFan={(enabled) =>
                  runAction(() => api.setMaxFan(enabled), (r) => setControlState(r.state))
                }
                onLogoLight={(enabled) =>
                  runAction(() => api.setLogoLight(enabled), (r) => setControlState(r.state))
                }
                onKeyboard={(payload: { mode?: 'off' | 'cyclic' | 'fixed'; brightness?: number; color?: RgbColor }) =>
                  runAction(() => api.setKeyboard(payload), (r) => setControlState(r.state))
                }
                onLocks={(payload) =>
                  runAction(() => api.setLocks(payload), (r) => setControlState(r.state))
                }
                onRequestGpuMode={(mode) => setPendingGpuMode(mode)}
              />
            </div>

            <div
              ref={(el) => { panelRefs.current.fancurve = el; }}
              role="tabpanel"
              aria-labelledby="tab-fancurve"
              className="tab-panel"
              hidden
            >
              <FanCurveEditor
                runtime={fanCurveStatus}
                writeUnlocked={writeUnlocked}
                busy={busy}
                onUnlockRequest={openUnlock}
                onSaveCurve={(cfg) =>
                  runAction(() => api.updateFanCurve(cfg), (r) => setFanCurveStatus(r.status))
                }
                onImportAppInfo={() =>
                  runAction(() => api.importFanCurveFromAppInfo(), (r) => setFanCurveStatus(r.status))
                }
              />
            </div>

            <div
              ref={(el) => { panelRefs.current.tuning = el; }}
              role="tabpanel"
              aria-labelledby="tab-tuning"
              className="tab-panel"
              hidden
            >
              <TuningDeck
                tuning={tuningState}
                writeUnlocked={writeUnlocked}
                busy={busy}
                onUnlockRequest={openUnlock}
                onApplyCpu={(payload) =>
                  runAction(() => api.applyCpuTuning(payload), (r) => setTuningState(r.state))
                }
                onApplyGpu={(payload) =>
                  runAction(() => api.applyGpuTuning(payload), (r) => setTuningState(r.state))
                }
                onRequestDangerousGpuPower={() =>
                  setDangerSpec({
                    id: 'gpu-power',
                    title: '高危确认：解除显卡功耗墙 (EC 0xE4)',
                    description:
                      '该操作会向 EC 0xE4 写入功耗解除序列，显卡到达 100°C 温度墙后会强制降频。请务必保证散热充足（建议配合强冷或高转速风扇曲线），异常关机可能需长按电源键 10 秒重置 EC。确定继续吗？',
                    confirmLabel: '确认解除功耗墙'
                  })
                }
                onRequestResetDefaults={() =>
                  setDangerSpec({
                    id: 'reset-defaults',
                    title: '确认恢复安全默认？',
                    description:
                      '将立即清零 GPU 核心/显存超频与锁频、关闭自定义风扇曲线、恢复睿频开启与 CO 归零，并切回平衡模式。',
                    confirmLabel: '确认全部还原'
                  })
                }
              />
            </div>

            <div
              ref={(el) => { panelRefs.current.profiles = el; }}
              role="tabpanel"
              aria-labelledby="tab-profiles"
              className="tab-panel"
              hidden
            >
              <ProfilesPanel
                profiles={profiles}
                writeUnlocked={writeUnlocked}
                busy={busy}
                onUnlockRequest={openUnlock}
                onApplyProfile={(id) =>
                  runAction(
                    () => api.applyProfile(id),
                    (r) => {
                      setControlState(r.deviceState);
                      setFanCurveStatus(r.fanCurveStatus);
                      setTuningState(r.tuningState);
                    }
                  )
                }
                onSaveProfile={async (name, desc) => {
                  await runAction(
                    () => api.saveProfile(name, desc),
                    () => refreshProfiles()
                  );
                }}
                onDeleteProfile={(id) =>
                  runAction(() => api.deleteProfile(id), () => refreshProfiles())
                }
              />
            </div>
          </div>
        </section>
      </main>

      <PinUnlockDialog
        open={pinDialogOpen}
        error={pinError}
        onSubmit={handleUnlock}
        onDismiss={() => setPinDialogOpen(false)}
      />

      <GpuConfirmDialog
        targetMode={pendingGpuMode}
        onConfirm={(mode) => {
          setPendingGpuMode(null);
          runAction(() => api.setGpuMode(mode), (r) => setControlState(r.state));
        }}
        onDismiss={() => setPendingGpuMode(null)}
      />

      <DangerConfirmDialog
        spec={dangerSpec}
        onConfirm={(id) => {
          setDangerSpec(null);
          if (id === 'gpu-power') {
            runAction(() => api.disableGpuPowerLimit(), (r) => setTuningState(r.state));
          } else {
            runAction(() => api.resetTuningDefaults(), (r) => setTuningState(r.state));
          }
        }}
        onDismiss={() => setDangerSpec(null)}
      />

      <ConnectGuideDialog
        open={connectOpen}
        status={status}
        onDismiss={() => setConnectOpen(false)}
      />
    </div>
  );
}
