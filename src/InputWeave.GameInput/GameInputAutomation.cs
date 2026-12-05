using System.Runtime.InteropServices;
using InputWeave.GameInput.Interop;

namespace InputWeave.GameInput;

/// <summary>
/// A GameInput automation wrapper for adding synthetic devices and injecting input readings in automated tests.
/// 用於在自動化測試中新增合成裝置並注入輸入讀數的 GameInput automation 包裝。
/// </summary>
/// <remarks>
/// This interface is intended for development and validation only; it requires setting the
/// <c>GAMEINPUT_AUTOMATION_ENABLE</c> environment variable to a positive integer before GameInput is first created
/// in the process, and is not available when running as SYSTEM.
/// 此介面僅供開發與驗證使用；必須在程序首次建立 GameInput 前將 <c>GAMEINPUT_AUTOMATION_ENABLE</c>
/// 環境變數設為正整數才會啟用，且無法於 SYSTEM 身分下使用。
/// </remarks>
public sealed class GameInputAutomation : IDisposable
{
    private readonly GameInputComHandle _handle;

    internal GameInputAutomation(IGameInputAutomation native)
    {
        _handle = new GameInputComHandle(native.Pointer);
    }

    /// <summary>
    /// Adds a synthetic GameInput device supporting the specified input kinds.
    /// 新增支援指定輸入種類的合成 GameInput 裝置。
    /// </summary>
    /// <param name="supportedInput">The input kinds supported by the synthetic device. 合成裝置支援的輸入種類。</param>
    /// <returns>The identifier assigned to the synthetic device. 配發給合成裝置的識別碼。</returns>
    /// <exception cref="GameInputException">The native automation call failed. 原生自動化呼叫失敗。</exception>
    public AppLocalDeviceId AddDevice(GameInputKind supportedInput)
    {
        using ComLease<IGameInputAutomation> call = EnterNative();
        int hResult = call.Native.AddDevice(supportedInput, out AppLocalDeviceId deviceId);
        GameInputException.ThrowIfFailed(hResult);
        return deviceId;
    }

    /// <summary>
    /// Removes a previously added synthetic GameInput device.
    /// 移除先前新增的合成 GameInput 裝置。
    /// </summary>
    /// <param name="deviceId">The synthetic device identifier returned by <see cref="AddDevice"/>. 由 <see cref="AddDevice"/> 傳回的合成裝置識別碼。</param>
    /// <exception cref="GameInputException">The native automation call failed. 原生自動化呼叫失敗。</exception>
    public void RemoveDevice(in AppLocalDeviceId deviceId)
    {
        AppLocalDeviceId localDeviceId = deviceId;
        using ComLease<IGameInputAutomation> call = EnterNative();
        int hResult = call.Native.RemoveDevice(ref localDeviceId);
        GameInputException.ThrowIfFailed(hResult);
    }

    /// <summary>
    /// Injects a synthetic gamepad reading for the specified synthetic device.
    /// 為指定的合成裝置注入一筆合成遊戲手把讀數。
    /// </summary>
    /// <param name="deviceId">The synthetic gamepad device identifier. 合成遊戲手把裝置識別碼。</param>
    /// <param name="state">The gamepad state to inject. 要注入的遊戲手把狀態。</param>
    /// <exception cref="GameInputException">The native automation call failed. 原生自動化呼叫失敗。</exception>
    public unsafe void InjectGamepadReading(in AppLocalDeviceId deviceId, in GameInputGamepadState state)
    {
        AppLocalDeviceId localDeviceId = deviceId;
        GameInputGamepadState localState = state;
        using ComLease<IGameInputAutomation> call = EnterNative();
        int hResult = call.Native.InjectGamepadReading(ref localDeviceId, (IntPtr)(&localState));
        GameInputException.ThrowIfFailed(hResult);
    }

    /// <summary>
    /// Injects synthetic keyboard key states for the specified synthetic device.
    /// 為指定的合成裝置注入合成鍵盤按鍵狀態。
    /// </summary>
    /// <param name="deviceId">The synthetic keyboard device identifier. 合成鍵盤裝置識別碼。</param>
    /// <param name="keys">The active key states to inject; pass an empty array to release all keys. 要注入的作用中按鍵狀態；傳入空陣列代表釋放所有按鍵。</param>
    /// <exception cref="ArgumentNullException"><paramref name="keys"/> is <see langword="null"/>. <paramref name="keys"/> 為 <see langword="null"/>。</exception>
    /// <exception cref="GameInputException">The native automation call failed. 原生自動化呼叫失敗。</exception>
    public unsafe void InjectKeyboardReading(in AppLocalDeviceId deviceId, GameInputKeyState[] keys)
    {
#if NET8_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(keys);
        InjectKeyboardReading(in deviceId, keys.AsSpan());
#else
        if (keys is null)
        {
            throw new ArgumentNullException(nameof(keys));
        }

        AppLocalDeviceId localDeviceId = deviceId;
        using ComLease<IGameInputAutomation> call = EnterNative();
        fixed (GameInputKeyState* keysPointer = keys)
        {
            int hResult = call.Native.InjectKeyboardReading(ref localDeviceId, (uint)keys.Length, (IntPtr)keysPointer);
            GameInputException.ThrowIfFailed(hResult);
        }
#endif
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// Injects synthetic keyboard key states for the specified synthetic device.
    /// 為指定的合成裝置注入合成鍵盤按鍵狀態。
    /// </summary>
    /// <param name="deviceId">The synthetic keyboard device identifier. 合成鍵盤裝置識別碼。</param>
    /// <param name="keys">The active key states to inject; pass an empty span to release all keys. 要注入的作用中按鍵狀態；傳入空 span 代表釋放所有按鍵。</param>
    /// <exception cref="GameInputException">The native automation call failed. 原生自動化呼叫失敗。</exception>
    public unsafe void InjectKeyboardReading(in AppLocalDeviceId deviceId, ReadOnlySpan<GameInputKeyState> keys)
    {
        AppLocalDeviceId localDeviceId = deviceId;
        using ComLease<IGameInputAutomation> call = EnterNative();
        fixed (GameInputKeyState* keysPointer = keys)
        {
            int hResult = call.Native.InjectKeyboardReading(ref localDeviceId, (uint)keys.Length, (IntPtr)keysPointer);
            GameInputException.ThrowIfFailed(hResult);
        }
    }
#endif

    /// <summary>
    /// Injects a synthetic mouse reading for the specified synthetic device.
    /// 為指定的合成裝置注入一筆合成滑鼠讀數。
    /// </summary>
    /// <param name="deviceId">The synthetic mouse device identifier. 合成滑鼠裝置識別碼。</param>
    /// <param name="state">The mouse state to inject. 要注入的滑鼠狀態。</param>
    /// <exception cref="GameInputException">The native automation call failed. 原生自動化呼叫失敗。</exception>
    public unsafe void InjectMouseReading(in AppLocalDeviceId deviceId, in GameInputMouseState state)
    {
        AppLocalDeviceId localDeviceId = deviceId;
        GameInputMouseState localState = state;
        using ComLease<IGameInputAutomation> call = EnterNative();
        int hResult = call.Native.InjectMouseReading(ref localDeviceId, (IntPtr)(&localState));
        GameInputException.ThrowIfFailed(hResult);
    }

    /// <summary>
    /// Releases the COM reference held by the automation wrapper.
    /// 釋放 automation 包裝持有的 COM 參考。
    /// </summary>
    public void Dispose()
    {
        _handle.Dispose();
        GC.SuppressFinalize(this);
    }

    internal ComLease<IGameInputAutomation> EnterNative()
    {
        return _handle.Acquire<IGameInputAutomation>(nameof(GameInputAutomation));
    }
}
