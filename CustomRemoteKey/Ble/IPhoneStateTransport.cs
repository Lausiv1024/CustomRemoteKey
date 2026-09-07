using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace CustomRemoteKey.Ble;

/// <summary>同期処理が必要とする、認証済み端末への送信機能。</summary>
internal interface IPhoneStateTransport
{
    int PduSizeFor(Guid deviceId);
    List<Guid> AuthenticatedDeviceIds();
    Task NotifyStateAsync(byte[] payload, Guid target);
}
