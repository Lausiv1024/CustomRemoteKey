using System;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CustomRemoteKey.Scripting
{
    /// <summary>
    /// スクリプトからの HTTP (Phase 8)。<c>crk.Http</c>。
    ///
    /// **「他のアプリと連携」の実需の大半はここで埋まる。**
    /// OBS の WebSocket も Discord の Webhook も Home Assistant の API も
    /// 結局 HTTP なので、プラグイン機構 (Phase 10) を待たずに繋がる。
    ///
    /// <see cref="HttpClient"/> は **1 個を使い回す**。押すたびに new すると
    /// ソケットを食い潰す (SocketException になるまで気づかない類の事故)。
    ///
    /// 渡された <see cref="CancellationToken"/> をすべての呼び出しに載せるので、
    /// 応答の無い相手に当たってもスクリプトのタイムアウトで切れる。
    /// </summary>
    public sealed class CrkHttp
    {
        // タイムアウトはスクリプト側の打ち切り (既定 5 秒) より長くしておく。
        // ここが短いと、どちらの制限で切れたのか分からなくなる。
        static readonly HttpClient shared = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(100),
        };

        readonly CancellationToken ct;

        internal CrkHttp(CancellationToken ct)
        {
            this.ct = ct;
        }

        /// <summary>
        /// ヘッダを足したい・応答コードを見たいときの逃げ道。
        /// **打ち切りは効かない**ので、使うときは自分で <c>crk.Cancelled</c> を渡すこと。
        /// </summary>
        public HttpClient Client => shared;

        /// <summary>GET して本文を文字列で返す。</summary>
        public async Task<string> GetAsync(string url)
        {
            ct.ThrowIfCancellationRequested();

            using (var response = await shared.GetAsync(url, ct).ConfigureAwait(false))
                return await ReadAsync(response).ConfigureAwait(false);
        }

        /// <summary>POST して本文を文字列で返す。既定は JSON として送る。</summary>
        public async Task<string> PostAsync(string url, string body,
                                            string contentType = "application/json")
        {
            ct.ThrowIfCancellationRequested();

            using (var content = new StringContent(body ?? "", Encoding.UTF8, contentType))
            using (var response = await shared.PostAsync(url, content, ct).ConfigureAwait(false))
                return await ReadAsync(response).ConfigureAwait(false);
        }

        /// <summary>
        /// 本文を読む。
        ///
        /// **エラー応答でも本文を捨てない。** API は 400 番台の本文に
        /// 理由を書いてくることが多く、そこを握り潰すと原因が分からなくなる。
        /// </summary>
        static async Task<string> ReadAsync(HttpResponseMessage response)
        {
            string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (response.IsSuccessStatusCode) return text;

            throw new HttpRequestException(
                string.Format("{0} {1}: {2}", (int)response.StatusCode, response.ReasonPhrase, text));
        }
    }
}
