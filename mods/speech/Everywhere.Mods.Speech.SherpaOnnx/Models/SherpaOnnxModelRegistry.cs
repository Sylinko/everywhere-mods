namespace Everywhere.Mods.Speech.SherpaOnnx.Models;

/// <summary>
/// Registry of built-in Sherpa-ONNX Zipformer streaming speech recognition models.
/// </summary>
public sealed class SherpaOnnxModelRegistry
{
    public const string DefaultModelId = "sherpa-onnx-streaming-zipformer-ar_en_id_ja_ru_th_vi_zh-2025-02-10";
    public const string DefaultPunctuationModelId = "sherpa-onnx-punct-ct-transformer-zh-en-vocab272727-2024-04-12-int8";

    private const string SmallBilingualZhEnModelId = "sherpa-onnx-streaming-zipformer-small-bilingual-zh-en-2023-02-16";
    private const string Chinese14MModelId = "sherpa-onnx-streaming-zipformer-zh-14M-2023-02-23";
    private const string English20MModelId = "sherpa-onnx-streaming-zipformer-en-20M-2023-02-17";

    public SherpaOnnxPunctuationModelMetadata PunctuationModel { get; } = new(
        Id: DefaultPunctuationModelId,
        DisplayName: "CT-Transformer Punctuation (ZH / EN)",
        DisplayNameKey: LocaleKey.SherpaOnnxPunctuationModel_ZhEn_Name,
        LanguageSummaryKey: LocaleKey.SherpaOnnxPunctuationModel_ZhEn_Languages,
        ArchiveFileName: $"{DefaultPunctuationModelId}.tar.bz2",
        ArchiveSize: 64_717_756L,
        ArchiveSha256: "c0d5aa5f8eeb686032345e180bedf39319dc2e0556781c6264bcadba8328a6e1",
        ModelFile: "model.int8.onnx",
        Mirrors:
        [
            new(
                "github",
                $"https://github.com/k2-fsa/sherpa-onnx/releases/download/punctuation-models/{DefaultPunctuationModelId}.tar.bz2")
        ]);

    public IReadOnlyList<SherpaOnnxModelMetadata> Models { get; } =
    [
        new(
            Id: DefaultModelId,
            DisplayName: "Sherpa ONNX Streaming Zipformer 8-language",
            DisplayNameKey: LocaleKey.SherpaOnnxModel_Multilingual_Name,
            LanguageSummaryKey: LocaleKey.SherpaOnnxModel_Multilingual_Languages,
            SupportedLanguages: ["ar-SA", "en-US", "id-ID", "ja-JP", "ru-RU", "th-TH", "vi-VN", "zh-CN"],
            ArchiveFileName: $"{DefaultModelId}.tar.bz2",
            ArchiveSize: 258_986_573L,
            ArchiveSha256: "c363a8a3561edce3e6c127b44b76be12f2e3144d1ac865329316f44f0272cb94",
            RequiredFiles: new SherpaOnnxTransducerFiles(
                Encoder: "encoder-epoch-75-avg-11-chunk-16-left-128.int8.onnx",
                Decoder: "decoder-epoch-75-avg-11-chunk-16-left-128.onnx",
                Joiner: "joiner-epoch-75-avg-11-chunk-16-left-128.int8.onnx",
                Tokens: "tokens.txt",
                BpeModel: "bpe.model"),
            RuntimeOptions: DefaultRuntimeOptions,
            Mirrors: MakeHuggingFaceMirrors(DefaultModelId),
            IsRecommended: true),

        new(
            Id: SmallBilingualZhEnModelId,
            DisplayName: "Sherpa ONNX Streaming Zipformer Bilingual (ZH/EN)",
            DisplayNameKey: LocaleKey.SherpaOnnxModel_BilingualZhEn_Name,
            LanguageSummaryKey: LocaleKey.SherpaOnnxModel_BilingualZhEn_Languages,
            SupportedLanguages: ["zh-CN", "en-US"],
            ArchiveFileName: $"{SmallBilingualZhEnModelId}.tar.bz2",
            ArchiveSize: 458_187_351L,
            ArchiveSha256: "2b7c63322b32e5e0f2526043a1103366119ca58dd615cd7105a37c01db9553d7",
            RequiredFiles: new SherpaOnnxTransducerFiles(
                Encoder: "encoder-epoch-99-avg-1.int8.onnx",
                Decoder: "decoder-epoch-99-avg-1.onnx",
                Joiner: "joiner-epoch-99-avg-1.int8.onnx",
                Tokens: "tokens.txt"),
            RuntimeOptions: DefaultRuntimeOptions,
            Mirrors: MakeHuggingFaceMirrors(SmallBilingualZhEnModelId)),

        new(
            Id: Chinese14MModelId,
            DisplayName: "Sherpa ONNX Streaming Zipformer Chinese 14M",
            DisplayNameKey: LocaleKey.SherpaOnnxModel_Chinese14M_Name,
            LanguageSummaryKey: LocaleKey.SherpaOnnxModel_Chinese14M_Languages,
            SupportedLanguages: ["zh-CN"],
            ArchiveFileName: $"{Chinese14MModelId}.tar.bz2",
            ArchiveSize: 74_004_050L,
            ArchiveSha256: "2cbd71b640d9c37d3784f29367333a4577b0398b62e9deeed418170b081cba8b",
            RequiredFiles: new SherpaOnnxTransducerFiles(
                Encoder: "encoder-epoch-99-avg-1.int8.onnx",
                Decoder: "decoder-epoch-99-avg-1.onnx",
                Joiner: "joiner-epoch-99-avg-1.int8.onnx",
                Tokens: "tokens.txt"),
            RuntimeOptions: DefaultRuntimeOptions,
            Mirrors: MakeAllMirrors(Chinese14MModelId)),

        new(
            Id: English20MModelId,
            DisplayName: "Sherpa ONNX Streaming Zipformer English 20M",
            DisplayNameKey: LocaleKey.SherpaOnnxModel_English20M_Name,
            LanguageSummaryKey: LocaleKey.SherpaOnnxModel_English20M_Languages,
            SupportedLanguages: ["en-US"],
            ArchiveFileName: $"{English20MModelId}.tar.bz2",
            ArchiveSize: 127_887_156L,
            ArchiveSha256: "9c559283e8498d3fe95913c79ca1cb454bb26281ac2b102b41306c7d752765d9",
            RequiredFiles: new SherpaOnnxTransducerFiles(
                Encoder: "encoder-epoch-99-avg-1.int8.onnx",
                Decoder: "decoder-epoch-99-avg-1.onnx",
                Joiner: "joiner-epoch-99-avg-1.int8.onnx",
                Tokens: "tokens.txt"),
            RuntimeOptions: DefaultRuntimeOptions,
            Mirrors: MakeAllMirrors(English20MModelId))
    ];

    private static SherpaOnnxRuntimeOptions DefaultRuntimeOptions => new(
        SampleRate: 16000,
        FeatureDim: 80,
        DecodingMethod: "greedy_search",
        MaxActivePaths: 4,
        ThreadCount: 2,
        Provider: "cpu",
        EnableEndpoint: true,
        Rule1MinTrailingSilence: 2.4f,
        Rule2MinTrailingSilence: 1.2f,
        Rule3MinUtteranceLength: 20f);

    public SherpaOnnxModelMetadata GetDefaultModel() => GetModel(DefaultModelId);

    public SherpaOnnxModelMetadata GetModel(string? modelId)
    {
        var id = string.IsNullOrWhiteSpace(modelId) ? DefaultModelId : modelId.Trim();
        return Models.FirstOrDefault(model => string.Equals(model.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Models[0];
    }

    public ISherpaOnnxModelPackage GetPackage(string? modelId)
    {
        if (!string.IsNullOrWhiteSpace(modelId) &&
            string.Equals(modelId.Trim(), PunctuationModel.Id, StringComparison.OrdinalIgnoreCase))
        {
            return PunctuationModel;
        }

        return GetModel(modelId);
    }

    public IEnumerable<ISherpaOnnxModelPackage> EnumerateAllPackages()
    {
        foreach (var model in Models)
        {
            yield return model;
        }

        yield return PunctuationModel;
    }

    private static IReadOnlyList<SherpaOnnxModelMirror> MakeHuggingFaceMirrors(string modelId) =>
    [
        new("huggingface", $"https://huggingface.co/xumo/onnx_models/resolve/main/{modelId}.tar.bz2"),
        new("hf-mirror", $"https://hf-mirror.com/xumo/onnx_models/resolve/main/{modelId}.tar.bz2")
    ];

    private static IReadOnlyList<SherpaOnnxModelMirror> MakeAllMirrors(string modelId) =>
    [
        new("huggingface", $"https://huggingface.co/xumo/onnx_models/resolve/main/{modelId}.tar.bz2"),
        new("github", $"https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/{modelId}.tar.bz2"),
        new("hf-mirror", $"https://hf-mirror.com/xumo/onnx_models/resolve/main/{modelId}.tar.bz2")
    ];
}
