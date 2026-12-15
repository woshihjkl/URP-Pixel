# URP Pixel

Unity 中的等距像素风渲染管线演示项目。

![54c7d1a27e1df25e540daaea0725e8](D:\wechat\xwechat_files\wxid_pufhd0958w0q22_38bf\temp\RWTemp\2026-12\98c73ebfb32f0ad7164285114af2cb6d\354c7d1a27e1df25e540daaea0725e80.png)

## 环境

- Unity：6000.6.12f1
- URP：17.6.0
- 色彩空间：Linear
- 渲染路径：Forward
- 输入：Input System（`Assets/InputSystem_Actions.inputactions`）

## 打开方式

1. 用 Unity Hub 添加本目录并打开工程，首次打开会重新生成 `Library`。
2. 打开场景 `Assets/Scenes/P1_Setup.unity`。
3. 进入 Play 模式。

内部分辨率固定为 640×360，最终放大到 Game 视图。

## 操作

- `WASD`：平移相机
- 鼠标右键拖动：旋转相机
- 滚轮：缩放

## 主要功能

- 640×360 内部渲染 + 锐化升采样
- 相机像素吸附与亚像素补偿
- 深度/法线描边（剪影、折痕、凸边高光）
- Toon 阶梯光照（`IsoPixel/ToonLit`）
- 精灵草叶、地面补丁噪声、地面到草的颜色同步
- 昼夜循环与云影（`DayNightController`）

## 目录

- `Assets/Shaders/`：URP 后处理、ToonLit、草地着色器
- `Assets/Rendering/`：URP Renderer Feature
- `Assets/Scripts/`：相机与昼夜控制器
- `Assets/Editor/`：场景、材质、草地与视角工具
- `Assets/Materials/`、`Assets/Textures/`、`Assets/Meshes/`：美术资源
