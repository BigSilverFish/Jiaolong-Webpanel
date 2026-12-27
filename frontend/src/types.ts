export interface CpuMetrics {
  name: string;
  temperatureC: number;
  usagePercent: number;
  powerWatts: number;
  clockMhz: number;
}

export interface GpuMetrics {
  name: string;
  temperatureC: number;
  usagePercent: number;
  clockMhz: number;
  memoryUsedMb: number;
  memoryTotalMb: number;
  powerWatts: number;
}

export interface FanMetrics {
  cpuRpm: number;
  gpuRpm: number;
  source: string;
}

export interface MemoryMetrics {
  usedGb: number;
  totalGb: number;
  usagePercent: number;
}

export interface DiskMetrics {
  usedGb: number;
  totalGb: number;
  usagePercent: number;
}

export interface PowerMetrics {
  acType: string;
  onAc: boolean;
}

export interface TelemetrySnapshot {
  timestampMs: number;
  isMock: boolean;
  cpu: CpuMetrics;
  gpu: GpuMetrics;
  fans: FanMetrics;
  memory: MemoryMetrics;
  disk: DiskMetrics;
  power: PowerMetrics;
}

export interface RgbColor {
  r: number;
  g: number;
  b: number;
}

export interface DeviceControlState {
  performanceMode: 'quiet' | 'balance' | 'performance' | 'unknown';
  maxFan: boolean;
  logoLight: boolean;
  keyboardMode: 'off' | 'cyclic' | 'fixed' | 'custom' | 'unknown';
  keyboardBrightness: number;
  keyboardColor: RgbColor;
  fnLock: boolean;
  tpLock: boolean;
  gpuMode: 'hybrid' | 'discrete' | 'unknown';
  acType: string;
  pendingRebootForGpuMode: boolean;
  wmiAvailable: boolean;
  lastError?: string | null;
}

export interface FanCurvePoint {
  tempC: number;
  rpm: number;
}

export interface FanCurveConfig {
  enabled: boolean;
  sensorSource: 'max' | 'cpu' | 'gpu';
  hysteresisC: number;
  emergencyTempC: number;
  points: FanCurvePoint[];
}

export interface FanCurveRuntimeStatus {
  config: FanCurveConfig;
  activeTempC: number;
  targetRpm: number;
  watchdogTriggered: boolean;
  lastAppliedAtMs: number;
  lastError?: string | null;
}

export interface FanCurveActionResult {
  success: boolean;
  message: string;
  status: FanCurveRuntimeStatus;
}

export interface CpuTuningState {
  shortPowerWatts: number;
  longPowerWatts: number;
  tempWallC: number;
  curveOptimizerAllCore: number;
  turboBoostEnabled: boolean;
  maxCpuClockMhz: number;
  powerOverlay: 'min' | 'balanced' | 'max';
}

export interface GpuTuningState {
  coreOffsetMhz: number;
  memoryOffsetMhz: number;
  maxClockMhz: number;
  powerLimitDisabled: boolean;
}

export interface TuningState {
  cpu: CpuTuningState;
  gpu: GpuTuningState;
  nvApiAvailable: boolean;
  smuAvailable: boolean;
  lastError?: string | null;
}

export interface TuningActionResult {
  success: boolean;
  message: string;
  state: TuningState;
}

export interface SceneProfile {
  id: string;
  name: string;
  description: string;
  builtIn: boolean;
  performanceMode: 'quiet' | 'balance' | 'performance';
  maxFan: boolean;
  logoLight: boolean;
  fanCurve: FanCurveConfig;
  cpu: CpuTuningState;
  gpu: GpuTuningState;
}

export interface ProfileApplyResult {
  success: boolean;
  message: string;
  profile: SceneProfile;
  deviceState: DeviceControlState;
  fanCurveStatus: FanCurveRuntimeStatus;
  tuningState: TuningState;
}

export interface PanelStatus {
  appName: string;
  phase: string;
  port: number;
  isAdministrator: boolean;
  wmiAvailable: boolean;
  mockMode: boolean;
  writeUnlocked: boolean;
  telemetryIntervalMs: number;
  lanUrls: string[];
  adbCommand: string;
}

export interface TelemetryStreamPacket {
  type: string;
  telemetry: TelemetrySnapshot;
  deviceState: DeviceControlState;
  writeUnlocked: boolean;
  fanCurveStatus?: FanCurveRuntimeStatus;
  tuningState?: TuningState;
}

export interface ControlActionResult {
  success: boolean;
  message: string;
  state: DeviceControlState;
}
