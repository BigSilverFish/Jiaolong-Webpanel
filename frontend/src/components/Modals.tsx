import { useEffect, useRef, useState } from 'react';
import QRCode from 'qrcode';
import type { PanelStatus } from '../types';

function useModalDialog(
  open: boolean,
  onClose: (returnValue: string) => void,
  lightDismiss = false
) {
  const ref = useRef<HTMLDialogElement>(null);

  useEffect(() => {
    const dialog = ref.current;
    if (!dialog) return;

    if (open && !dialog.open) {
      dialog.showModal();
    } else if (!open && dialog.open) {
      dialog.close();
    }
  }, [open]);

  useEffect(() => {
    const dialog = ref.current;
    if (!dialog) return;

    const handleClose = () => {
      const value = dialog.returnValue;
      dialog.returnValue = '';
      onClose(value);
    };

    dialog.addEventListener('close', handleClose);
    return () => dialog.removeEventListener('close', handleClose);
  }, [onClose]);

  useEffect(() => {
    const dialog = ref.current;
    if (!dialog || !lightDismiss || 'closedBy' in HTMLDialogElement.prototype) {
      return;
    }

    let pressedOutside = false;
    const isOutside = (e: PointerEvent) => {
      const r = dialog.getBoundingClientRect();
      return e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom;
    };

    const onDown = (e: PointerEvent) => {
      pressedOutside = isOutside(e);
    };
    const onUp = (e: PointerEvent) => {
      if (pressedOutside && isOutside(e) && dialog.open) {
        dialog.close();
      }
    };

    dialog.addEventListener('pointerdown', onDown);
    dialog.addEventListener('pointerup', onUp);
    return () => {
      dialog.removeEventListener('pointerdown', onDown);
      dialog.removeEventListener('pointerup', onUp);
    };
  }, [lightDismiss]);

  return ref;
}

interface PinDialogProps {
  open: boolean;
  error: string | null;
  onSubmit: (pin: string) => Promise<void>;
  onDismiss: () => void;
}

export function PinUnlockDialog({ open, error, onSubmit, onDismiss }: PinDialogProps) {
  const [pin, setPin] = useState('');
  const [submitting, setSubmitting] = useState(false);

  const dialogRef = useModalDialog(open, () => {
    setPin('');
    onDismiss();
  }, true);

  const handleConfirm = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!pin.trim()) return;
    setSubmitting(true);
    try {
      await onSubmit(pin.trim());
      setPin('');
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <dialog
      ref={dialogRef}
      aria-labelledby="pin-dialog-title"
      {...({ closedby: 'any' } as Record<string, string>)}
      className="modal-dialog"
    >
      <div className="modal-body">
        <h1 id="pin-dialog-title">输入 PIN 解锁硬件控制</h1>
        <p className="muted-copy">默认 PIN 为 `1234`（可在后端 `appsettings.json` 中修改）。</p>
        <form onSubmit={handleConfirm}>
          <input
            type="password"
            inputMode="numeric"
            autoComplete="one-time-code"
            placeholder="请输入 PIN 码"
            autoFocus
            value={pin}
            onChange={(e) => setPin(e.target.value)}
            className="pin-input"
          />
          {error && <p className="error-text">{error}</p>}
          <div className="modal-actions">
            <button type="button" className="btn-secondary" onClick={onDismiss}>
              取消
            </button>
            <button type="submit" className="btn-primary" disabled={submitting || !pin.trim()}>
              {submitting ? '验证中…' : '解锁控制'}
            </button>
          </div>
        </form>
      </div>
    </dialog>
  );
}

interface GpuConfirmDialogProps {
  targetMode: 'hybrid' | 'discrete' | null;
  onConfirm: (mode: 'hybrid' | 'discrete') => void;
  onDismiss: () => void;
}

export function GpuConfirmDialog({ targetMode, onConfirm, onDismiss }: GpuConfirmDialogProps) {
  const dialogRef = useModalDialog(targetMode !== null, (returnValue) => {
    if (returnValue === 'confirm' && targetMode) {
      onConfirm(targetMode);
    } else {
      onDismiss();
    }
  });

  const label = targetMode === 'discrete' ? '独显直连 (Discrete)' : '混合输出 (Hybrid)';

  return (
    <dialog ref={dialogRef} aria-labelledby="gpu-dialog-title" className="modal-dialog">
      <div className="modal-body">
        <h1 id="gpu-dialog-title">确认切换显卡模式？</h1>
        <p className="muted-copy">
          即将把显卡输出模式切换为 <strong>{label}</strong>。
          为避免数据丢失，系统<strong>不会</strong>自动重启；写入成功后请手动保存工作并重启电脑生效。
        </p>
        <form method="dialog" className="modal-actions">
          <button type="submit" value="confirm" className="btn-danger">
            确认写入
          </button>
          <button type="submit" value="cancel" className="btn-secondary" autoFocus>
            取消
          </button>
        </form>
      </div>
    </dialog>
  );
}

export interface DangerConfirmSpec {
  id: 'gpu-power' | 'reset-defaults';
  title: string;
  description: string;
  confirmLabel: string;
}

interface DangerConfirmDialogProps {
  spec: DangerConfirmSpec | null;
  onConfirm: (id: DangerConfirmSpec['id']) => void;
  onDismiss: () => void;
}

export function DangerConfirmDialog({ spec, onConfirm, onDismiss }: DangerConfirmDialogProps) {
  const dialogRef = useModalDialog(spec !== null, (returnValue) => {
    if (returnValue === 'confirm' && spec) {
      onConfirm(spec.id);
    } else {
      onDismiss();
    }
  });

  return (
    <dialog ref={dialogRef} aria-labelledby="danger-dialog-title" className="modal-dialog">
      <div className="modal-body">
        <h1 id="danger-dialog-title">{spec?.title ?? '确认高危操作'}</h1>
        <p className="muted-copy">{spec?.description ?? ''}</p>
        <form method="dialog" className="modal-actions">
          <button type="submit" value="confirm" className="btn-danger">
            {spec?.confirmLabel ?? '确认执行'}
          </button>
          <button type="submit" value="cancel" className="btn-secondary" autoFocus>
            取消
          </button>
        </form>
      </div>
    </dialog>
  );
}

interface ConnectGuideDialogProps {
  open: boolean;
  status: PanelStatus | null;
  onDismiss: () => void;
}

export function ConnectGuideDialog({ open, status, onDismiss }: ConnectGuideDialogProps) {
  const urls = status?.lanUrls ?? [`http://${window.location.host}`];
  const [selectedUrl, setSelectedUrl] = useState(urls[0]);
  const [qrDataUrl, setQrDataUrl] = useState<string>('');
  const [copiedText, setCopiedText] = useState<string | null>(null);

  useEffect(() => {
    if (urls.length > 0 && !urls.includes(selectedUrl)) {
      setSelectedUrl(urls[0]);
    }
  }, [urls, selectedUrl]);

  useEffect(() => {
    if (!open || !selectedUrl) return;
    QRCode.toDataURL(selectedUrl, {
      width: 180,
      margin: 1,
      color: { dark: '#090d16', light: '#f1f5f9' }
    })
      .then(setQrDataUrl)
      .catch(() => setQrDataUrl(''));
  }, [open, selectedUrl]);

  const dialogRef = useModalDialog(open, () => {
    setCopiedText(null);
    onDismiss();
  }, true);

  const copyText = async (text: string) => {
    try {
      await navigator.clipboard.writeText(text);
      setCopiedText(text);
      window.setTimeout(() => setCopiedText(null), 1600);
    } catch {
      // Clipboard may be unavailable on non-HTTPS origins.
    }
  };

  return (
    <dialog
      ref={dialogRef}
      aria-labelledby="connect-dialog-title"
      {...({ closedby: 'any' } as Record<string, string>)}
      className="modal-dialog modal-dialog-wide"
    >
      <div className="modal-body">
        <h1 id="connect-dialog-title">平板扫码连接与全屏副屏指南</h1>
        <div className="qr-connect-grid">
          <div className="qr-box">
            {qrDataUrl && (
              <img src={qrDataUrl} alt={`扫码打开 ${selectedUrl}`} width={168} height={168} className="qr-img" />
            )}
            <span className="muted-copy">平板相机扫码直达</span>
          </div>
          <div className="guide-section">
            <h2>1. 选择局域网地址（安卓 / iPad 通用）</h2>
            <ul className="url-list">
              {urls.map((url) => (
                <li key={url} className={selectedUrl === url ? 'is-selected-url' : ''}>
                  <button type="button" className="url-select-btn" onClick={() => setSelectedUrl(url)}>
                    <code>{url}</code>
                  </button>
                  <button type="button" className="btn-mini" onClick={() => copyText(url)}>
                    {copiedText === url ? '已复制' : '复制'}
                  </button>
                </li>
              ))}
            </ul>
          </div>
        </div>
        <div className="guide-section">
          <h2>2. 安卓平板 USB 有线直连（零延迟 + 充电）</h2>
          <p className="muted-copy">开启平板 USB 调试并插上 Type-C 线后，在电脑端执行：</p>
          <div className="code-row">
            <code>{status?.adbCommand ?? 'adb reverse tcp:5180 tcp:5180'}</code>
            <button
              type="button"
              className="btn-mini"
              onClick={() => copyText(status?.adbCommand ?? 'adb reverse tcp:5180 tcp:5180')}
            >
              {copiedText === (status?.adbCommand ?? 'adb reverse tcp:5180 tcp:5180') ? '已复制' : '复制'}
            </button>
          </div>
          <p className="muted-copy">随后在安卓平板浏览器打开 <code>http://localhost:{status?.port ?? 5180}</code> 即可。</p>
        </div>
        <div className="guide-section">
          <h2>3. 添加到主屏幕全屏使用</h2>
          <p className="muted-copy">
            安卓 Chrome/Edge 点击右上角菜单 →「添加到主屏幕」；iPad Safari 点击「分享」图标 →「添加到主屏幕」。
          </p>
        </div>
        <form method="dialog" className="modal-actions">
          <button type="submit" value="close" className="btn-primary" autoFocus>
            关闭
          </button>
        </form>
      </div>
    </dialog>
  );
}
