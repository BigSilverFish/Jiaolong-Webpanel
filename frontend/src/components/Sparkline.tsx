import { useId } from 'react';

interface SparklineProps {
  values: number[];
  min?: number;
  max?: number;
  color: string;
  label: string;
}

export function Sparkline({ values, min = 0, max = 100, color, label }: SparklineProps) {
  const gradId = useId();
  const width = 280;
  const height = 56;
  const safeValues = values.length > 1 ? values : [values[0] ?? 0, values[0] ?? 0];
  const range = Math.max(1, max - min);

  const points = safeValues.map((val, idx) => {
    const x = (idx / (safeValues.length - 1)) * width;
    const clamped = Math.min(max, Math.max(min, val));
    const y = height - ((clamped - min) / range) * (height - 8) - 4;
    return `${x.toFixed(1)},${y.toFixed(1)}`;
  });

  const polyline = points.join(' ');
  const area = `0,${height} ${polyline} ${width},${height}`;

  return (
    <svg
      className="sparkline"
      viewBox={`0 0 ${width} ${height}`}
      preserveAspectRatio="none"
      role="img"
      aria-label={label}
    >
      <defs>
        <linearGradient id={gradId} x1="0" y1="0" x2="0" y2="1">
          <stop offset="0%" stopColor={color} stopOpacity="0.32" />
          <stop offset="100%" stopColor={color} stopOpacity="0.02" />
        </linearGradient>
      </defs>
      <polygon points={area} fill={`url(#${gradId})`} />
      <polyline
        points={polyline}
        fill="none"
        stroke={color}
        strokeWidth="2.4"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
    </svg>
  );
}
