# 品牌资产接线

当前源码使用已审核的 `Assets/Brand/tracefold-brand-b.ico` 作为桌面可执行文件图标，并在 `MainWindow` 创建时通过 `AppWindow.SetIcon` 设置窗口图标。该 `.ico` 以 `Content` 复制到 build output 和 publish output，运行时从 `AppContext.BaseDirectory` 的固定相对路径定位。

该接线只覆盖可执行文件与窗口入口，不创建快捷方式、不写注册表，也不保证 Explorer、任务栏或其他系统界面已经刷新或完成视觉验证。真实窗口和发布包的图标表现仍需在获准的真实桌面环境中单独确认。
