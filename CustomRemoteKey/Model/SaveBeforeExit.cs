using System;
using System.Threading.Tasks;

namespace CustomRemoteKey.Model
{
    internal enum SaveFailureChoice { Cancel, Retry, Discard }

    internal static class SaveBeforeExit
    {
        // true が返るまで接続停止などの終了処理を始めない。
        internal static async Task<bool> ConfirmAsync(Func<bool> save,
            Func<Task<SaveFailureChoice>> ask)
        {
            while (!save())
            {
                var choice = await ask();
                if (choice == SaveFailureChoice.Cancel) return false;
                if (choice == SaveFailureChoice.Discard) return true;
            }
            return true;
        }
    }
}
