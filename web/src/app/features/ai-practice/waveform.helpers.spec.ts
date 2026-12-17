/**
 * waveform.helpers(票 137 R-137-3/4、票 261 §6)同目录单测 —— 补边界。
 * 既有覆盖:practice-ticket137.spec.ts(柱形与基频主路径)、shadow-t261-ux.spec.ts(线形主路径);
 * 本文件补退化输入、钳制、截断与降采样分支。口径源:源码头注(定稿 R-137-3 / R-137-4)。
 */
import { describe, expect, it } from '@jest/globals';
import {
  computeWaveBarsFromSamples, estimateAvgF0, valuesToLinePoints, valuesToMirroredLinePoints
} from './waveform.helpers';

const sine = (hz: number, sr: number, seconds: number, amp = 0.5) =>
  Float32Array.from({ length: Math.round(sr * seconds) }, (_, i) => amp * Math.sin((2 * Math.PI * hz * i) / sr));

describe('valuesToLinePoints', () => {
  it('点数 < 2 或 maxV 非正 → 空串', () => {
    expect(valuesToLinePoints([])).toBe('');
    expect(valuesToLinePoints([50])).toBe('');
    expect(valuesToLinePoints([1, 2], 0)).toBe('');
    expect(valuesToLinePoints([1, 2], -1)).toBe('');
    expect(valuesToLinePoints([1, 2], NaN)).toBe('');
  });

  it('两点:x 0→1000,y 下沿锚定', () => {
    expect(valuesToLinePoints([0, 100])).toBe('0.0,100.0 1000.0,0.0');
  });

  it('越界值钳到 [0, maxV]', () => {
    expect(valuesToLinePoints([-5, 250])).toBe('0.0,100.0 1000.0,0.0');
  });

  it('count 截前 count 点,x 仍按全长等分;count < 2 → 空串', () => {
    expect(valuesToLinePoints([0, 50, 100], 100, 2)).toBe('0.0,100.0 500.0,50.0');
    expect(valuesToLinePoints([0, 50, 100], 100, 1)).toBe('');
    expect(valuesToLinePoints([0, 50, 100], 100, 0)).toBe('');
  });

  it('自定义 maxV(0~1 尺度)', () => {
    expect(valuesToLinePoints([0.5, 1], 1)).toBe('0.0,50.0 1000.0,0.0');
  });
});

describe('valuesToMirroredLinePoints', () => {
  it('退化输入 → 两个空串', () => {
    expect(valuesToMirroredLinePoints([])).toEqual(['', '']);
    expect(valuesToMirroredLinePoints([1])).toEqual(['', '']);
    expect(valuesToMirroredLinePoints([1, 2], 0)).toEqual(['', '']);
    expect(valuesToMirroredLinePoints([1, 2, 3], 100, 1)).toEqual(['', '']);
  });

  it('中线 50 对称,越界钳制', () => {
    expect(valuesToMirroredLinePoints([-1, 200])).toEqual(['0.0,50.0 1000.0,0.0', '0.0,50.0 1000.0,100.0']);
  });
});

describe('computeWaveBarsFromSamples', () => {
  it('空数据 / bars ≤ 0 → null', () => {
    expect(computeWaveBarsFromSamples([])).toBeNull();
    expect(computeWaveBarsFromSamples([1, 2], 0)).toBeNull();
    expect(computeWaveBarsFromSamples([1, 2], -1)).toBeNull();
  });

  it('全零 → null', () => {
    expect(computeWaveBarsFromSamples(new Float32Array(1000))).toBeNull();
  });

  it('默认 56 根,按峰值归一化到 100,取绝对值', () => {
    const data = Float32Array.from({ length: 560 }, (_, i) => (i === 3 ? -0.8 : 0.1));
    const bars = computeWaveBarsFromSamples(data)!;
    expect(bars).toHaveLength(56);
    expect(bars[0]).toBe(100);
    expect(bars[1]).toBe(13); // round(0.1/0.8*100)=12.5→13
  });

  it('下限 6', () => {
    expect(computeWaveBarsFromSamples([0.01, 1], 2)).toEqual([6, 100]);
    expect(computeWaveBarsFromSamples([0, 1], 2)).toEqual([6, 100]);
  });

  it('样本少于 bars:block=1,超出数据的柱为空 → 6', () => {
    expect(computeWaveBarsFromSamples([1, 1, 1], 5)).toEqual([100, 100, 100, 6, 6]);
  });

  it('样本数不能整除 bars 时尾部余数样本不参与(现行规则)', () => {
    const data = new Float32Array(10);
    data[9] = 1; // block=3,只看 0..8
    expect(computeWaveBarsFromSamples(data, 3)).toBeNull();
  });
});

describe('estimateAvgF0', () => {
  it('空数据 / 采样率非正或 NaN → null', () => {
    expect(estimateAvgF0([], 16000)).toBeNull();
    expect(estimateAvgF0([0.1, 0.2], 0)).toBeNull();
    expect(estimateAvgF0([0.1, 0.2], -8000)).toBeNull();
    expect(estimateAvgF0([0.1, 0.2], NaN)).toBeNull();
  });

  it('降采样后不足 2 点 → null', () => {
    expect(estimateAvgF0([0.5], 8000)).toBeNull();
    expect(estimateAvgF0([0.5, 0.5, 0.5], 16000)).toBeNull(); // factor 2 → n=1
  });

  it('过短音频使滞后区间为空 → null', () => {
    expect(estimateAvgF0(sine(200, 8000, 10 / 8000), 8000)).toBeNull();
  });

  it('全静音 / 低于 -60 dBFS 底线 → null(绝不返回 0)', () => {
    expect(estimateAvgF0(new Float32Array(8000), 8000)).toBeNull();
    expect(estimateAvgF0(sine(200, 8000, 1, 1e-4), 8000)).toBeNull();
  });

  it('纯正弦 200 Hz @ 8 kHz ≈ 200,返回整数', () => {
    const f0 = estimateAvgF0(sine(200, 8000, 1), 8000)!;
    expect(Number.isInteger(f0)).toBe(true);
    expect(Math.abs(f0 - 200)).toBeLessThanOrEqual(3);
  });

  it('48 kHz 输入走降采样分支(factor 6)仍估出 120 Hz 左右', () => {
    const f0 = estimateAvgF0(sine(120, 48000, 1), 48000)!;
    expect(Math.abs(f0 - 120)).toBeLessThanOrEqual(3);
  });

  it('前半静音后半浊音:静音帧被门限剔除,不拉低均值', () => {
    const voiced = sine(250, 8000, 0.5);
    const data = new Float32Array(8000);
    data.set(voiced, 4000);
    const f0 = estimateAvgF0(data, 8000)!;
    expect(Math.abs(f0 - 250)).toBeLessThanOrEqual(4);
  });

  it('长录音(帧数 > 300)也能给出结果', () => {
    const f0 = estimateAvgF0(sine(180, 8000, 20), 8000)!; // 400 帧,抽 300
    expect(Math.abs(f0 - 180)).toBeLessThanOrEqual(3);
  });
});
