import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpParams, HttpResponse } from '@angular/common/http';
import { Observable, catchError, map, throwError } from 'rxjs';
import { environment } from '../../../environments/environment';
import { I18nService } from '../i18n/i18n.service';
import { describeApiError } from './api-error.helpers';

/**
 * 统一的 HTTP 访问层。
 *
 * 为什么不让组件直接注入 HttpClient:
 *   1. 基址、错误处理、查询参数拼装只写一遍,改一处全局生效
 *   2. 组件里不出现 URL 字符串 —— 后端改路径时前端只需改这里
 *   3. 空值参数统一过滤(否则会发出 ?search=null 这种脏请求)
 */
@Injectable({ providedIn: 'root' })
export class ApiClient {
  private readonly http = inject(HttpClient);
  private readonly i18n = inject(I18nService);
  private readonly base = environment.apiBaseUrl;

  get<T>(path: string, params?: Record<string, unknown>): Observable<T> {
    return this.http.get<T>(this.url(path), { params: toParams(params) })
      .pipe(catchError(this.rethrow));
  }

  post<T>(path: string, body?: unknown): Observable<T> {
    return this.http.post<T>(this.url(path), body ?? {})
      .pipe(catchError(this.rethrow));
  }

  /** ★ 票111 段3:If-Match 头组装(version = DTO 回传的读时 xmin;null/undefined = 不带头,服务端兼容 LWW)。 */
  static ifMatch(version?: number | null): Record<string, string> | undefined {
    return version === null || version === undefined ? undefined : { 'If-Match': `"${version}"` };
  }

  put<T>(path: string, body?: unknown): Observable<T> {
    return this.http.put<T>(this.url(path), body ?? {})
      .pipe(catchError(this.rethrow));
  }

  patch<T>(path: string, body?: unknown): Observable<T> {
    return this.http.patch<T>(this.url(path), body ?? {})
      .pipe(catchError(this.rethrow));
  }

  /** S08:DELETE 带 JSON 请求体(账号删除需要密码或邮箱确认)。 */
  deleteWithBody<T>(path: string, body: unknown): Observable<T> {
    return this.http.request<T>('DELETE', this.url(path), { body })
      .pipe(catchError(this.rethrow));
  }

  /** ★ 票111 段3:可选 headers 通道(向后兼容 —— 既有调用不传 headers,行为零变化)。 */
  delete<T>(path: string, headers?: Record<string, string>): Observable<T> {
    return this.http.delete<T>(this.url(path), { headers })
      .pipe(catchError(this.rethrow));
  }

  /** 上传文件(录音等)。用 FormData,不设 Content-Type —— 让浏览器自动带 boundary。 */
  upload<T>(path: string, file: File, extra?: Record<string, string>,
    headers?: Record<string, string>): Observable<T> {
    const fd = new FormData();
    fd.append('file', file, file.name);
    for (const [k, v] of Object.entries(extra ?? {})) fd.append(k, v);
    return this.http.post<T>(this.url(path), fd, { headers })
      .pipe(catchError(this.rethrow));
  }

  /**
   * POST 并拿回二进制(示范朗读的 MP3 合成结果)。
   *
   * 为什么单独一个方法:HttpClient 默认按 JSON 解析响应,
   * 音频流那样做会直接报解析错。这里显式声明 responseType: 'blob'。
   *
   * ★ 第三十三轮(Forrest:要看到底消没消耗额度):
   *   改为 `observe: 'response'` 并把 `X-Tts-Cache` 响应头一并交给调用方 ——
   *   后端用这个头如实标记这次是**本地缓存命中(hit,未花额度)**
   *   还是**真调了 Azure(miss,消耗了额度)**。
   *   只把 Blob 交出去的话,前端就无从知道到底花没花钱,只能猜。
   *
   * 兼容性:调用方若只关心字节,用 `.pipe(map(r => r.body))` 取即可;
   * 这里改为返回完整响应而非 Blob,是为了让「消耗」对上层可见。
   */
  postBlobWithHeaders(path: string, body?: unknown): Observable<HttpResponse<Blob>> {
    return this.http.post(this.url(path), body ?? {}, {
      responseType: 'blob',
      observe: 'response'
    }).pipe(catchError(this.rethrow));
  }

  /**
   * POST 并拿回二进制(只要字节,不要响应头)。
   *
   * ⚠️ 注意:`observe: 'response'` 下 Angular 默认会**过滤掉**未在
   *   `Access-Control-Expose-Headers` 列出的响应头。后端 /tts 已显式
   *   expose `X-Tts-Cache`,所以 postBlobWithHeaders 拿得到;
   *   若日后新增头,记得同步后端 expose,否则前端读到 null。
   */
  postBlob(path: string, body?: unknown): Observable<Blob> {
    return this.postBlobWithHeaders(path, body).pipe(map((r) => r.body as Blob));
  }

  /**
   * GET 并拿回二进制(录音回放)。
   *
   * ★ 第二十六轮:这个方法是"401 修复"的关键。
   *   录音回放端点 [Authorize] 保护,而 <audio src="/api/..."> 这种用法
   *   **由浏览器直接发请求,不会带 Authorization 头** → 必 401。
   *   正确做法:走 HttpClient(拦截器会自动附 Bearer,并享受 401 自动刷新),
   *   responseType:'blob' 拿回二进制,再用 URL.createObjectURL 交给 <audio>。
   */
  getBlob(path: string): Observable<Blob> {
    return this.http.get(this.url(path), { responseType: 'blob' })
      .pipe(catchError(this.rethrow));
  }

  /**
   * 用已有 FormData 做 POST。
   * 与 upload() 的区别:upload 接收单个 File,这里适合**多字段**表单
   * (录音上传要同时带 durationSeconds / contentType / language)。
   */
  postForm<T>(path: string, form: FormData, headers?: Record<string, string>): Observable<T> {
    return this.http.post<T>(this.url(path), form, { headers })
      .pipe(catchError(this.rethrow));
  }

  private url(path: string): string {
    return path.startsWith('http') ? path : `${this.base}${path.startsWith('/') ? '' : '/'}${path}`;
  }

  /**
   * 把后端的 ProblemDetails 转成可读中文提示,同时保留原始错误供调用方判断状态码。
   *
   * ★ 第四十九轮(Forrest 报"界面提示与日志对不上")修复要点:
   *   1. **detail/title 优先透传** —— 后端给的第一手原因永远比前端猜的准。
   *   2. 只有后端**确实没给**任何文案时,才用状态码兜底。
   *   3. 框架 [Authorize] 的 401 是**空响应体**(Content-Length: 0),
   *      Angular 解析不出 e.error → 旧代码只会给一句"登录已过期",
   *      更糟的是空 body 会让 detail/title 双双为 undefined,退化成语义模糊的"请求失败"。
   *      这里补上从响应头 WWW-Authenticate 提取 error_description 的兜底。
   */
  private rethrow = (err: unknown): Observable<never> => {
    const described = describeApiError(err, this.i18n);
    return throwError(() => Object.assign(new Error(described.message), {
      status: described.status, code: described.code, original: err
    }));
  };
}

function toParams(params?: Record<string, unknown>): HttpParams {
  let p = new HttpParams();
  for (const [k, v] of Object.entries(params ?? {})) {
    // null/undefined/空串不发送 —— 避免后端把 "null" 当字符串解析
    if (v === null || v === undefined || v === '') continue;
    p = p.set(k, String(v));
  }
  return p;
}
