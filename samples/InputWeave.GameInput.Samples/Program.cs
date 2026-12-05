using System.Diagnostics;
using InputWeave.GameInput;
using InputWeave.GameInput.Interop;
using Microsoft.Extensions.DependencyInjection;

Console.OutputEncoding = System.Text.Encoding.UTF8;

string[] knownFlags =
[
    "--rumble",
    "--forcefeedback",
    "--rawreport",
    "--mapping",
    "--async",
    "--events",
    "--di",
    "--poll",
    "--automation",
    "--help",
    "-h"
];

bool HasFlag(string flag)
{
    return args.Any(argument => string.Equals(argument, flag, StringComparison.OrdinalIgnoreCase));
}

bool enableRumble = HasFlag("--rumble");
bool enableForceFeedback = HasFlag("--forcefeedback");
bool enableRawReport = HasFlag("--rawreport");
bool enableMapping = HasFlag("--mapping");
bool enableAsync = HasFlag("--async");
bool enableEvents = HasFlag("--events");
bool enableDi = HasFlag("--di");
bool enablePoll = HasFlag("--poll");
bool enableAutomation = HasFlag("--automation");

string? unknownArgument = args.FirstOrDefault(argument => !knownFlags.Any(flag => string.Equals(argument, flag, StringComparison.OrdinalIgnoreCase)));

if (HasFlag("--help") || HasFlag("-h"))
{
    PrintUsage();
    return;
}

if (unknownArgument is not null)
{
    Console.WriteLine($"未知參數：{unknownArgument}");
    PrintUsage();
    return;
}

try
{
    PrintHeader(enableRumble);

    using GameInputDeviceManager manager = GameInputDeviceManager.Create();
    IReadOnlyList<GameInputDeviceInfoSnapshot> snapshots = manager.RefreshDevices();

    PrintDevices(manager, snapshots);
    PrintGamepadSnapshot(manager);
    PrintOtherInputSnapshots(manager);
    DemonstrateDispatcherAndCallback();
    DemonstrateHapticsAndRumble(manager, enableRumble);

    if (enableForceFeedback)
    {
        DemonstrateForceFeedback(manager);
    }

    if (enableRawReport)
    {
        DemonstrateRawReport(manager);
    }

    if (enableMapping)
    {
        DemonstrateMapping(manager);
    }

    if (enableAsync)
    {
        await DemonstrateAsyncApisAsync(manager);
    }

    if (enableEvents)
    {
        DemonstrateEventsAndObservable(manager);
    }

    if (enableDi)
    {
        DemonstrateDependencyInjection();
    }

    if (enablePoll)
    {
        DemonstrateNonBlockingGamepadPoll(manager);
    }

    if (enableAutomation)
    {
        DemonstrateAutomation();
    }
}
catch (DllNotFoundException ex)
{
    Console.WriteLine("GameInput.dll 無法載入。請確認目標機器已安裝支援的 Windows GameInput runtime 或隨應用程式安裝 GameInput redist。");
    Console.WriteLine(ex.Message);
}
catch (EntryPointNotFoundException ex)
{
    Console.WriteLine("目前載入的 GameInput.dll 不含必要進入點。請確認 GameInput runtime 版本符合 Microsoft.GameInput 4.1.315。");
    Console.WriteLine(ex.Message);
}
catch (GameInputException ex) when (ex.IsNotFound)
{
    Console.WriteLine($"找不到符合條件的 GameInput 裝置或讀取資料：0x{ex.HResult:X8} {ex.Message}");
}
catch (GameInputException ex)
{
    Console.WriteLine($"GameInput 呼叫失敗：0x{ex.HResult:X8} {ex.Message}");
}

static void PrintUsage()
{
    Console.WriteLine("InputWeave.GameInput quickstart sample");
    Console.WriteLine();
    Console.WriteLine("用法：");
    Console.WriteLine("  dotnet run --project samples/InputWeave.GameInput.Samples");
    Console.WriteLine("  dotnet run --project samples/InputWeave.GameInput.Samples -- --rumble");
    Console.WriteLine("  dotnet run --project samples/InputWeave.GameInput.Samples -- --forcefeedback");
    Console.WriteLine("  dotnet run --project samples/InputWeave.GameInput.Samples -- --rawreport");
    Console.WriteLine("  dotnet run --project samples/InputWeave.GameInput.Samples -- --mapping");
    Console.WriteLine("  dotnet run --project samples/InputWeave.GameInput.Samples -- --async");
    Console.WriteLine("  dotnet run --project samples/InputWeave.GameInput.Samples -- --events");
    Console.WriteLine("  dotnet run --project samples/InputWeave.GameInput.Samples -- --di");
    Console.WriteLine("  dotnet run --project samples/InputWeave.GameInput.Samples -- --poll");
    Console.WriteLine("  dotnet run --project samples/InputWeave.GameInput.Samples -- --automation");
    Console.WriteLine();
    Console.WriteLine("預設只做唯讀列舉、polling 與 callback 示範。各旗標可疊加使用，示範對應的進階功能：");
    Console.WriteLine("  --rumble        對支援裝置短暫輸出低強度震動。");
    Console.WriteLine("  --forcefeedback 建立並執行一個明確的 force feedback effect。");
    Console.WriteLine("  --rawreport     讀取並印出目前 raw device report 的原始位元組。");
    Console.WriteLine("  --mapping       建立 input mapper 並查詢 gamepad 按鈕/軸映射資訊。");
    Console.WriteLine("  --async         示範 RefreshDevicesAsync/WaitForGamepadAsync 等非同步 API。");
    Console.WriteLine("  --events        示範 DeviceChanged event 與 DeviceChanges/IObservable 訂閱。");
    Console.WriteLine("  --di            示範透過 ServiceCollection 以 DI 註冊並解析 GameInputDeviceManager。");
    Console.WriteLine("  --automation    示範 IGameInputAutomation 合成裝置與輸入注入（需 GAMEINPUT_AUTOMATION_ENABLE=1）。");
    Console.WriteLine("  --poll          示範熱插拔安全、無阻塞手把輪詢迴圈（Non-blocking Hot-plug Polling Loop）。");
}

static void PrintHeader(bool enableRumble)
{
    WriteSection("啟動");
    Console.WriteLine("InputWeave.GameInput v0.0.1 quickstart sample");
    Console.WriteLine(enableRumble
        ? "Rumble 測試：已啟用，僅會對支援裝置短暫輸出低強度震動。"
        : "Rumble 測試：未啟用，預設不會觸發任何硬體震動。");
}

static void PrintDevices(GameInputDeviceManager manager, IReadOnlyList<GameInputDeviceInfoSnapshot> snapshots)
{
    WriteSection("裝置列舉");
    Console.WriteLine($"已列舉裝置：{snapshots.Count}");

    if (snapshots.Count == 0)
    {
        Console.WriteLine("沒有找到已連線的 GameInput 裝置。接上控制器、鍵盤或滑鼠後再執行可看到裝置資訊。");
        return;
    }

    for (int index = 0; index < snapshots.Count; index++)
    {
        GameInputDeviceInfoSnapshot snapshot = snapshots[index];
        bool status = index < manager.Devices.Count && manager.Devices[index].IsConnected();
        Console.WriteLine($"API 4：XInput={snapshot.XInputDeviceIndex?.ToString() ?? "無"}；燈光={snapshot.SupportedLightingGroups}；觸控表面={snapshot.TouchSurfaces.Count}；Feature Reports={snapshot.FeatureReports.Count}");
        Console.WriteLine(
            $"{index + 1}. {GetDisplayName(snapshot)} / {status} / {snapshot.SupportedInput} / Rumble:{snapshot.SupportedRumbleMotors} / VID:{snapshot.VendorId:X4} PID:{snapshot.ProductId:X4}");
    }
}

static void PrintGamepadSnapshot(GameInputDeviceManager manager)
{
    WriteSection("Gamepad polling");

    if (!manager.TryGetFirstGamepad(out GameInputDevice? device, out GameInputDeviceInfoSnapshot snapshot))
    {
        Console.WriteLine("目前沒有支援 gamepad input kind 的裝置；略過 gamepad snapshot。");
        return;
    }

    if (manager.GetCurrentGamepad(device) is not { } gamepad)
    {
        Console.WriteLine($"已找到 gamepad 裝置「{GetDisplayName(snapshot)}」，但目前沒有可讀取的 gamepad snapshot。");
        Console.WriteLine("如果應用程式需要背景輸入，請在實際程式中呼叫 EnableBackgroundInput(true)。");
        return;
    }

    GameInputGamepadState state = gamepad.State;
    Console.WriteLine($"裝置：{GetDisplayName(snapshot)}");
    Console.WriteLine($"Timestamp：{gamepad.Timestamp}");
    Console.WriteLine($"Buttons：{state.Buttons}");
    Console.WriteLine($"Triggers：L={state.LeftTrigger:F2}, R={state.RightTrigger:F2}");
    Console.WriteLine($"Thumbsticks：L=({state.LeftThumbstickX:F2}, {state.LeftThumbstickY:F2}), R=({state.RightThumbstickX:F2}, {state.RightThumbstickY:F2})");
}

static void PrintOtherInputSnapshots(GameInputDeviceManager manager)
{
    WriteSection("其他輸入快照");

    bool printed = false;
    if (manager.GetCurrentKeyboard() is { } keyboard)
    {
        Console.WriteLine($"Keyboard：目前作用中按鍵 {keyboard.Keys.Count} 個。");
        printed = true;
    }

    if (manager.GetCurrentMouse() is { } mouse)
    {
        Console.WriteLine($"Mouse：Buttons={mouse.State.Buttons}, Position=({mouse.State.PositionX}, {mouse.State.PositionY})。");
        printed = true;
    }

    if (manager.GetCurrentSensors() is { } sensors)
    {
        Console.WriteLine($"Sensors：OrientationW={sensors.State.OrientationW:F2}, Heading={sensors.State.HeadingInDegreesFromMagneticNorth:F2}。");
        printed = true;
    }

    if (!printed)
    {
        Console.WriteLine("目前沒有 keyboard、mouse 或 sensors snapshot；沒有對應輸入或暫時沒有資料時這是正常結果。");
    }
}

static void DemonstrateDispatcherAndCallback()
{
    WriteSection("Dispatcher 與 callback");

    using GameInputClient client = GameInputClient.Create();
    using GameInputDispatcher dispatcher = client.CreateDispatcher();
    using GameInputDispatcherWaitHandle waitHandle = dispatcher.OpenSafeWaitHandle();

    int deviceCallbackCount = 0;
    int readingCallbackCount = 0;
    using GameInputCallbackRegistration deviceRegistration = client.RegisterDeviceCallback(
        null,
        GameInputKind.GameInputKindGamepad,

        (deviceEvent, device) =>
        {
            _ = Interlocked.Increment(ref deviceCallbackCount);
            Console.WriteLine($"Device callback：{deviceEvent} {device.GetDisplayName() ?? "(未命名裝置)"}");
        });
    using GameInputCallbackRegistration readingRegistration = client.RegisterReadingCallback(
        null,
        GameInputKind.GameInputKindGamepad,
        reading =>
        {
            if (!reading.TryGetGamepadSnapshot(out GamepadReadingSnapshot snapshotValue))
            {
                return;
            }

            int count = Interlocked.Increment(ref readingCallbackCount);
            if (count <= 3)
            {
                Console.WriteLine($"Reading callback：{snapshotValue.Timestamp} Buttons={snapshotValue.State.Buttons}");
            }
        });

    Console.WriteLine(waitHandle.IsInvalid
        ? "Dispatcher safe wait handle 無效；本次僅示範直接 Dispatch。"
        : "Dispatcher safe wait handle 已建立。");
    Console.WriteLine($"Device callback token：{deviceRegistration.Token}");
    Console.WriteLine($"Reading callback token：{readingRegistration.Token}");

    Stopwatch stopwatch = Stopwatch.StartNew();
    while (stopwatch.ElapsedMilliseconds < 250)
    {
        _ = dispatcher.Dispatch(1_000);
        Thread.Sleep(25);
    }

    if (deviceCallbackCount == 0)
    {
        Console.WriteLine("這次沒有收到裝置事件；沒有插拔或狀態變化時這是正常結果。");
    }

    if (readingCallbackCount == 0)
    {
        Console.WriteLine("這次沒有收到 gamepad reading callback；沒有輸入事件或沒有 gamepad 時這是正常結果。");
    }
}

static void DemonstrateHapticsAndRumble(GameInputDeviceManager manager, bool enableRumble)
{
    WriteSection("Haptics 與 rumble");

    if (!manager.TryGetFirstRumbleDevice(out GameInputDevice? device, out GameInputDeviceInfoSnapshot snapshot) &&
        !manager.TryGetFirstGamepad(out device, out snapshot))
    {
        Console.WriteLine("沒有可用裝置；略過 haptics 與 rumble。");
        return;
    }

    Console.WriteLine($"選用裝置：{GetDisplayName(snapshot)}");

    Console.WriteLine(device.TryGetHapticInfoSnapshot(out GameInputHapticInfoSnapshot hapticValue)
        ? $"Haptic endpoint：{hapticValue.AudioEndpointId} / Locations：{hapticValue.Locations.Count}"
        : "此裝置沒有 haptic 資訊。");

    if (!enableRumble)
    {
        Console.WriteLine("未傳入 --rumble；略過震動測試。");
        return;
    }

    if (snapshot.SupportedRumbleMotors == GameInputRumbleMotors.GameInputRumbleNone)
    {
        Console.WriteLine("此裝置未宣告支援 rumble motor；略過震動測試。");
        return;
    }

    try
    {
        using GameInputRumbleScope? rumble = device.StartRumbleScope(
            lowFrequency: 0.15f,
            highFrequency: 0.15f,
            leftTrigger: 0.10f,
            rightTrigger: 0.10f);
        if (rumble is null)
        {
            Console.WriteLine("裝置不支援這組 rumble 輸出；略過震動測試。");
            return;
        }

        Thread.Sleep(250);
        Console.WriteLine($"已對支援馬達輸出短暫低強度震動：{snapshot.SupportedRumbleMotors}");
    }
    catch (GameInputException ex)
    {
        Console.WriteLine($"震動測試失敗：0x{ex.HResult:X8} {ex.Message}");
    }
}

static void DemonstrateForceFeedback(GameInputDeviceManager manager)
{
    WriteSection("Force feedback");

    if (!manager.TryGetFirstGamepad(out GameInputDevice? device, out GameInputDeviceInfoSnapshot snapshot))
    {
        Console.WriteLine("目前沒有可測試 force feedback 的裝置。");
        return;
    }

    GameInputForceFeedbackEnvelope envelope = GameInputForceFeedback.Envelope(sustainDuration: 250_000);
    GameInputForceFeedbackMagnitude magnitude = GameInputForceFeedback.Magnitude(normal: 0.25f);
    GameInputForceFeedbackParams effectParams = GameInputForceFeedback.SineWave(magnitude, envelope, frequency: 20);

    if (!device.TryCreateForceFeedbackEffect(0, effectParams, out GameInputForceFeedbackEffect? effect))
    {
        Console.WriteLine($"裝置「{GetDisplayName(snapshot)}」不支援指定的 force feedback effect。");
        return;
    }

    using (effect)
    {
        effect.State = GameInputFeedbackEffectState.GameInputFeedbackRunning;
        Console.WriteLine($"已在裝置「{GetDisplayName(snapshot)}」上啟動 force feedback effect，State={effect.State}。");
        Thread.Sleep(250);
    }
}

static void DemonstrateRawReport(GameInputDeviceManager manager)
{
    WriteSection("Raw device report");

    if (manager.GetCurrentRawReport() is not { } report)
    {
        Console.WriteLine("目前沒有 raw device report；沒有支援 raw report 的裝置時這是正常結果。");
        return;
    }

    byte[] data = report.GetData();
    string hex = string.Join(' ', data.Take(16).Select(static value => value.ToString("X2")));
    Console.WriteLine($"Raw report：Id={report.Info.Id}, 長度={data.Length} bytes");
    Console.WriteLine($"前 16 bytes：{hex}");
}

static void DemonstrateMapping(GameInputDeviceManager manager)
{
    WriteSection("Input mapping");

    if (!manager.TryGetFirstGamepad(out GameInputDevice? device, out GameInputDeviceInfoSnapshot snapshot))
    {
        Console.WriteLine("目前沒有可查詢映射資訊的 gamepad 裝置。");
        return;
    }

    using GameInputMapper mapper = device.CreateInputMapper();
    Console.WriteLine($"已建立裝置「{GetDisplayName(snapshot)}」的 input mapper。");

    if (mapper.TryGetGamepadButtonMappingInfo(GameInputGamepadButtons.GameInputGamepadA, out GameInputButtonMapping buttonMapping))
    {
        Console.WriteLine($"GamepadA 按鈕映射：元素={buttonMapping.ControllerElementKind}, 索引={buttonMapping.ControllerIndex}, 反向={buttonMapping.IsInverted}, 開關方向={buttonMapping.SwitchPosition}");
    }
    else
    {
        Console.WriteLine("此裝置沒有 GamepadA 按鈕映射資訊。");
    }

    if (mapper.TryGetGamepadAxisMappingInfo(GameInputGamepadAxes.GameInputGamepadLeftThumbstickX, out GameInputAxisMapping axisMapping))
    {
        Console.WriteLine($"左搖桿 X 軸映射：元素={axisMapping.ControllerElementKind}, 索引={axisMapping.ControllerIndex}, 反向={axisMapping.IsInverted}, 雙按鈕={axisMapping.FromTwoButtons}");
    }
    else
    {
        Console.WriteLine("此裝置沒有左搖桿 X 軸映射資訊。");
    }
}

static async Task DemonstrateAsyncApisAsync(GameInputDeviceManager manager)
{
    WriteSection("非同步 API");

    IReadOnlyList<GameInputDeviceInfoSnapshot> refreshed = await manager.RefreshDevicesAsync();
    Console.WriteLine($"RefreshDevicesAsync 完成，裝置數：{refreshed.Count}");

    using CancellationTokenSource waitTimeout = new(TimeSpan.FromMilliseconds(500));
    try
    {
        using GameInputClient client = GameInputClient.Create();
        GamepadReadingSnapshot? gamepad = await client.WaitForGamepadAsync(cancellationToken: waitTimeout.Token);
        Console.WriteLine(gamepad is { } value
            ? $"WaitForGamepadAsync 收到 reading：Timestamp={value.Timestamp}"
            : "WaitForGamepadAsync 收到 reading，但沒有 gamepad 資料可轉換。");
    }
    catch (OperationCanceledException)
    {
        Console.WriteLine("WaitForGamepadAsync 在 500ms 內沒有收到新的 gamepad reading（逾時屬正常結果）。");
    }
}

static void DemonstrateEventsAndObservable(GameInputDeviceManager manager)
{
    WriteSection("事件與 IObservable");

    int eventCount = 0;
    int observableCount = 0;
    EventHandler<GameInputDeviceManagerEvent> handler = (_, e) =>
    {
        _ = Interlocked.Increment(ref eventCount);
        Console.WriteLine($"DeviceChanged：{e.Timestamp} {e.DeviceEvent}");
    };

    manager.DeviceChanged += handler;
    using IDisposable subscription = manager.DeviceChanges.Subscribe(new DelegateObserver(managerEvent =>
    {
        _ = Interlocked.Increment(ref observableCount);
    }));

    Console.WriteLine("已訂閱 DeviceChanged 與 DeviceChanges，等待 500ms 觀察是否有裝置事件（沒有插拔屬正常結果）。");
    Thread.Sleep(500);

    manager.DeviceChanged -= handler;
    Console.WriteLine($"事件觸發次數：event={eventCount}, observable={observableCount}");
}

static void DemonstrateDependencyInjection()
{
    WriteSection("依賴注入註冊");

    ServiceCollection services = new();
    services.AddGameInputDeviceManager();

    using ServiceProvider provider = services.BuildServiceProvider();
    GameInputDeviceManager resolved = provider.GetRequiredService<GameInputDeviceManager>();
    Console.WriteLine($"已透過 ServiceCollection 解析 GameInputDeviceManager，目前裝置快取數：{resolved.Devices.Count}");
}

static void DemonstrateNonBlockingGamepadPoll(GameInputDeviceManager manager)
{
    WriteSection("熱插拔安全手把輪詢（Non-blocking Hot-plug Polling）");
    Console.WriteLine("API 4 的 EnumerateDevices 與 RefreshDevices 內部包含 1.25 秒有界探索時間窗（Thread.Sleep）。");
    Console.WriteLine("本示範展示如何在不阻塞 60Hz 輪詢迴圈的前提下，結合 DeviceChanged 事件安全處理手把動態插拔。");

    GameInputDevice? activeGamepad = null;
    if (manager.TryGetFirstGamepad(out GameInputDevice? initialGamepad, out GameInputDeviceInfoSnapshot initialSnapshot))
    {
        activeGamepad = initialGamepad;
        Console.WriteLine($"初始作用中手把：{GetDisplayName(initialSnapshot)}");
    }
    else
    {
        Console.WriteLine("目前無可用手把，等待手把連接...");
    }

    int refreshCount = 0;
    EventHandler<GameInputDeviceManagerEvent> onDeviceChanged = (_, e) =>
    {
        Console.WriteLine($"[事件] 裝置狀態異動：{e.DeviceEvent} - {GetDisplayName(e.Device)}");
        if (e.DeviceEvent is GameInputDeviceEvent.GameInputDeviceEventConnected or GameInputDeviceEvent.GameInputDeviceEventDisconnected)
        {
            // 關鍵：在背景非同步更新快取，絕對不可在回呼或輪詢執行緒中同步呼叫 RefreshDevices()
            _ = Task.Run(async () =>
            {
                try
                {
                    await manager.RefreshDevicesAsync();
                    if (manager.TryGetFirstGamepad(out GameInputDevice? newGamepad, out GameInputDeviceInfoSnapshot newSnapshot))
                    {
                        GameInputDevice? old = Interlocked.Exchange(ref activeGamepad, newGamepad);
                        if (!ReferenceEquals(old, newGamepad))
                        {
                            Console.WriteLine($"[快取更新] 切換作用中手把：{GetDisplayName(newSnapshot)}");
                        }
                    }
                    else
                    {
                        _ = Interlocked.Exchange(ref activeGamepad, null);
                        Console.WriteLine("[快取更新] 目前已無可用手把。");
                    }

                    _ = Interlocked.Increment(ref refreshCount);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[快取更新失敗] {ex.Message}");
                }
            });
        }
    };

    manager.DeviceChanged += onDeviceChanged;
    try
    {
        Console.WriteLine("開始執行 3 秒輪詢示範（模擬 60Hz 遊戲迴圈，期間可插拔手把測試）...");
        GamepadReadingSnapshot previous = default;
        Stopwatch stopwatch = Stopwatch.StartNew();
        int frameCount = 0;
        while (stopwatch.ElapsedMilliseconds < 3000)
        {
            GameInputDevice? target = Volatile.Read(ref activeGamepad);
            if (target is not null && manager.TryGetCurrentGamepad(target, out GamepadReadingSnapshot gamepad))
            {
                if (gamepad.WasButtonPressed(previous, GameInputGamepadButtons.GameInputGamepadA))
                {
                    Console.WriteLine($"[Frame {frameCount}] 按下 A 鍵！");
                }

                previous = gamepad;
            }

            frameCount++;
            Thread.Sleep(16);
        }

        Console.WriteLine($"輪詢結束：共執行 {frameCount} frames，期間觸發 {refreshCount} 次背景快取更新。");
    }
    finally
    {
        manager.DeviceChanged -= onDeviceChanged;
    }
}

static void DemonstrateAutomation()
{
    WriteSection("自動化輸入注入（IGameInputAutomation）");

    using GameInputClient client = GameInputClient.Create();
    if (!client.TryCreateAutomation(out GameInputAutomation? automation))
    {
        Console.WriteLine("目前無法取得 IGameInputAutomation（E_NOINTERFACE）。");
        Console.WriteLine("請確認已安裝支援 GameInput 4.1 的執行階段，且在啟動程序前設定環境變數 GAMEINPUT_AUTOMATION_ENABLE=1（不可為 SYSTEM 身分）。");
        return;
    }

    using (automation)
    {
        AppLocalDeviceId deviceId = automation.AddDevice(GameInputKind.GameInputKindGamepad);
        try
        {
            automation.InjectGamepadReading(in deviceId, new GameInputGamepadState
            {
                Buttons = GameInputGamepadButtons.GameInputGamepadA,
                LeftTrigger = 0.5f,
                LeftThumbstickX = 0.75f
            });
            Console.WriteLine("已建立合成 Gamepad 並注入測試輸入讀數（Buttons=A, LeftTrigger=0.5, LeftThumbstickX=0.75）。");
        }
        finally
        {
            automation.RemoveDevice(in deviceId);
        }

        Console.WriteLine("已移除合成 Gamepad。");
    }
}

static string GetDisplayName(GameInputDeviceInfoSnapshot? snapshot)
{
    string? displayName = snapshot?.DisplayName;
    return string.IsNullOrWhiteSpace(displayName) ? "(未命名裝置)" : displayName;
}

static void WriteSection(string title)
{
    Console.WriteLine();
    Console.WriteLine($"== {title} ==");
}

internal sealed class DelegateObserver(Action<GameInputDeviceManagerEvent> onNext) : IObserver<GameInputDeviceManagerEvent>
{
    public void OnCompleted()
    {
    }

    public void OnError(Exception error)
    {
    }

    public void OnNext(GameInputDeviceManagerEvent value)
    {
        onNext(value);
    }
}
