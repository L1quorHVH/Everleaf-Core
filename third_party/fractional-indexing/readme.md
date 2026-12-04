# fractional-indexing

`upstream.js` 与 `LICENSE` 来自 [rocicorp/fractional-indexing v3.2.0](https://github.com/rocicorp/fractional-indexing/tree/v3.2.0)，许可 CC0-1.0。

`src/Everleaf.Core/Domain/FractionalIndex.cs` 为 base62 `generateKeyBetween` 的 C# 移植，保持整数进退位与分数中点算法；额外拒绝非 base62 字符。不采用自创排序算法。应用运行时不执行 JavaScript。

`vectors.json` 为使用原始实现、固定随机种子生成的输入输出夹具，由核心检查程序逐项对照。
