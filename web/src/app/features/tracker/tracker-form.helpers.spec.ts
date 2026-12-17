/**
 * tracker-form.helpers 单测:状态选项常量、下拉选中、空表单、Application→表单、trim。
 * 口径源:源码注释(#6 [DOCS:...] 前缀;新建状态不可越级;缺省值就地补)。
 */
import { afterEach, beforeEach, describe, expect, it, jest } from '@jest/globals';
import { Application } from '../../core/models/api.models';
import {
  CREATE_STATUS_OPTIONS, DRAWER_STATUS_OPTIONS, drawerSelectedOption, emptyForm, fromApplication,
  STATUS_ORDER, STATUS_PATH_FROM_SAVED, todayIso, trimForm
} from './tracker-form.helpers';

describe('状态常量', () => {
  it('抽屉下拉含全部 10 个状态,与 STATUS_ORDER 一致但不是同一引用', () => {
    expect(DRAWER_STATUS_OPTIONS).toEqual(STATUS_ORDER);
    expect(DRAWER_STATUS_OPTIONS).not.toBe(STATUS_ORDER);
    expect(STATUS_ORDER).toHaveLength(10);
  });

  it('新建可选状态中除 Saved 外都有从 Saved 出发的合法路径,且路径以目标状态结尾', () => {
    for (const s of CREATE_STATUS_OPTIONS.filter(x => x !== 'Saved')) {
      const path = STATUS_PATH_FROM_SAVED[s];
      expect(path).toBeDefined();
      expect(path[path.length - 1]).toBe(s);
    }
    expect(CREATE_STATUS_OPTIONS).not.toContain('Offer');
    expect(STATUS_PATH_FROM_SAVED['Interview']).toEqual(['Applied', 'Screen', 'Interview']);
  });
});

describe('drawerSelectedOption', () => {
  it('在可选项内返回自身', () => {
    expect(drawerSelectedOption('Offer')).toBe('Offer');
    expect(drawerSelectedOption('Withdrawn')).toBe('Withdrawn');
  });

  it('空值/未知值/大小写不符 → null', () => {
    expect(drawerSelectedOption(null)).toBeNull();
    expect(drawerSelectedOption(undefined)).toBeNull();
    expect(drawerSelectedOption('')).toBeNull();
    expect(drawerSelectedOption('Archived')).toBeNull();
    expect(drawerSelectedOption('offer')).toBeNull();
  });

  it('可传入自定义选项集', () => {
    expect(drawerSelectedOption('X', ['X'])).toBe('X');
    expect(drawerSelectedOption('Offer', [])).toBeNull();
  });
});

describe('todayIso / emptyForm(本地时区日期)', () => {
  beforeEach(() => {
    jest.useFakeTimers();
    jest.setSystemTime(new Date(2026, 0, 5, 23, 59, 0)); // 本地 2026-01-05 23:59
  });
  afterEach(() => { jest.useRealTimers(); });

  it('todayIso 补零为 YYYY-MM-DD', () => {
    expect(todayIso()).toBe('2026-01-05');
  });

  it('emptyForm 默认值', () => {
    expect(emptyForm()).toEqual({
      companyName: '', role: '', location: '', salary: '',
      status: 'Applied', priority: 'Medium', appliedDate: '2026-01-05', link: '',
      notes: '', needsConnectFirst: false, outreachMessage: '', sentDocuments: '', jdText: ''
    });
  });

  it('fromApplication:缺省字段补默认,appliedDate 缺失回落今天', () => {
    const a = { id: '1', companyId: 'c', companyName: 'Acme', role: 'SWE', status: 'Saved' } as Application;
    expect(fromApplication(a)).toEqual({
      companyName: 'Acme', role: 'SWE', location: '', salary: '', status: 'Saved', priority: 'Medium',
      appliedDate: '2026-01-05', link: '', notes: '', needsConnectFirst: false,
      outreachMessage: '', sentDocuments: '', jdText: ''
    });
  });

  it('fromApplication:status 缺失回落 Applied;空串 appliedDate 回落今天', () => {
    const a = { companyName: 'A', role: 'R', appliedDate: '' } as unknown as Application;
    const f = fromApplication(a);
    expect(f.status).toBe('Applied');
    expect(f.appliedDate).toBe('2026-01-05');
  });
});

describe('fromApplication', () => {
  const base = { id: '1', companyId: 'c', companyName: 'Acme', role: 'SWE', status: 'Applied' } as Application;

  it('appliedDate 截成前 10 位', () => {
    expect(fromApplication({ ...base, appliedDate: '2026-12-01T08:00:00Z' }).appliedDate).toBe('2026-12-01');
  });

  it('notes 开头的 [DOCS:...] 前缀拆到 sentDocuments,并吃掉其后空白', () => {
    const f = fromApplication({ ...base, notes: '[DOCS:Resume_Acme.pdf, CL.pdf]  \n referral from Bob' } as Application);
    expect(f.sentDocuments).toBe('Resume_Acme.pdf, CL.pdf');
    expect(f.notes).toBe('referral from Bob');
  });

  it('不在开头的 [DOCS:...] 不拆;空 DOCS 不匹配', () => {
    const f1 = fromApplication({ ...base, notes: 'x [DOCS:a.pdf]' } as Application);
    expect(f1.sentDocuments).toBe('');
    expect(f1.notes).toBe('x [DOCS:a.pdf]');
    const f2 = fromApplication({ ...base, notes: '[DOCS:]rest' } as Application);
    expect(f2.sentDocuments).toBe('');
    expect(f2.notes).toBe('[DOCS:]rest');
  });

  it('其余字段直传', () => {
    const f = fromApplication({
      ...base, location: 'NYC', salary: '200k', priority: 'High', link: 'https://x',
      needsConnectFirst: true, outreachMessage: 'msg', jdText: 'JD'
    } as Application);
    expect(f).toMatchObject({
      location: 'NYC', salary: '200k', priority: 'High', link: 'https://x',
      needsConnectFirst: true, outreachMessage: 'msg', jdText: 'JD'
    });
  });
});

describe('trimForm', () => {
  it('只 trim 指定的文本字段,sentDocuments / jdText / appliedDate 原样保留,不改原对象', () => {
    const f = {
      companyName: ' A ', role: ' R ', location: ' L ', salary: ' S ', status: 'Applied' as const,
      priority: ' High ', appliedDate: ' 2026-01-01 ', link: ' u ', notes: ' n ', needsConnectFirst: false,
      outreachMessage: ' o ', sentDocuments: ' d ', jdText: ' j '
    };
    const t = trimForm(f);
    expect(t).toEqual({
      companyName: 'A', role: 'R', location: 'L', salary: 'S', status: 'Applied',
      priority: ' High ', appliedDate: ' 2026-01-01 ', link: 'u', notes: 'n', needsConnectFirst: false,
      outreachMessage: 'o', sentDocuments: ' d ', jdText: ' j '
    });
    expect(t).not.toBe(f);
    expect(f.companyName).toBe(' A ');
  });
});
