// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json;
using Bicep.Core.Extensions;
using Bicep.Core.Json;

namespace Bicep.Core.Configuration
{
    public record FormattingConfiguration(
        IndentKind IndentKind = IndentKind.Space,
        NewlineKind NewlineKind = NewlineKind.LF,
        int IndentSize = 2,
        int Width = 120,
        bool InsertFinalNewline = true) : IWritableConfigurationSection
    {
        public static readonly FormattingConfiguration Default = new();

        private const int MinIndentSize = 0;

        private const int MaxIndentSize = 1000;

        private const int MinWidth = 0;

        private readonly int indentSize = GetValidIndentSize(IndentSize);

        private readonly int width = GetValidWidth(Width);

        public int IndentSize
        {
            get => indentSize;
            init => indentSize = GetValidIndentSize(value);
        }

        public int Width
        {
            get => width;
            init => width = GetValidWidth(value);
        }

        public static FormattingConfiguration Bind(JsonElement element) => element.ToNonNullObject<FormattingConfiguration>();

        public void WriteTo(Utf8JsonWriter writer) => JsonElementFactory.CreateElement(this).WriteTo(writer);

        private static int GetValidIndentSize(int indentSize) => Math.Min(MaxIndentSize, Math.Max(MinIndentSize, indentSize));

        private static int GetValidWidth(int width) => Math.Max(MinWidth, width);
    }
}
