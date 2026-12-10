# Translation Features

LocalizationManager supports automatic translation of resource keys using multiple translation providers.

## Table of Contents

- [Overview](#overview)
- [Supported Providers](#supported-providers)
- [Configuration](#configuration)
- [Commands](#commands)
- [Examples](#examples)
- [Translation Cache](#translation-cache)
- [Troubleshooting](#troubleshooting)
- [Plural Translation Support](#plural-translation-support)
- [Large Translation Jobs (DeepL, Android)](#large-translation-jobs-deepl-android)

## Overview

The translation feature allows you to automatically translate resource keys from a source language to one or more target languages. Translations are cached locally to reduce API costs and improve performance.

### Key Features

- **Multiple Providers**: Support for Google Cloud Translation, DeepL, LibreTranslate, Azure AI Translator, AI services (OpenAI, Claude, Ollama, Azure OpenAI), and free providers (Lingva, MyMemory)
- **Flexible Configuration**: 3-tier priority for API keys (environment variables → secure store → config file)
- **Smart Caching**: SQLite-based translation cache with 30-day expiration
- **Rate Limiting**: Built-in rate limiting (counted per API request, not per text)
- **Batch Processing**: Up to 50 texts per DeepL request; target languages run in parallel
- **Saved As It Goes**: Results are written after every batch; a rerun resumes where it stopped
- **Progress**: Per-language progress with texts done/total, characters sent and ETA
- **Placeholder Protection**: `%1$s`, `%d`, `{0}`, `<xliff:g>`, inline HTML, line breaks are protected and verified
- **Context, Formality, Glossary**: DeepL context from comments/key names/context file, per-language formality, project glossary
- **Dry Run Mode**: Count texts, characters and requests per language before spending quota
- **Pattern Matching**: Translate specific keys using wildcard patterns
- **Only Missing by Default**: Existing translations are kept unless `--overwrite` is given

## Supported Providers

### Google Cloud Translation

**Provider name**: `google`

**Features**:
- Supports 100+ languages
- High-quality neural machine translation
- Auto-detect source language
- Batch translation support

**Requirements**:
- Google Cloud Platform account
- Translation API enabled
- API key or service account credentials

**Rate limits**: Configurable (default: 100 requests/minute)

### DeepL

**Provider name**: `deepl`

**Features**:
- Highest quality translations
- Supports 30+ languages
- Batches up to 50 texts per request
- Placeholder protection via `tag_handling=xml` with ignored `<x>` tags
- `context` parameter (developer comments, key names, project context file)
- Per-language formality (`Translation.Formality`)
- Glossaries per language pair (`lrm-glossary.json`)
- Account usage: `lrm usage`

**Requirements**:
- DeepL API account (Free or Pro)
- API authentication key (store it with `lrm config set-api-key --provider deepl --key ...`;
  it is kept encrypted and never printed in logs or errors)

**Rate limits**: 300 requests/minute by default (`Translation.AIProviders.DeepL.RateLimitPerMinute`).
Each request carries up to 50 texts; the DeepL SDK also retries HTTP 429 with backoff.

### LibreTranslate

**Provider name**: `libretranslate`

**Features**:
- Open-source translation
- Self-hostable
- No API key required for public instances
- Supports 30+ languages

**Requirements**:
- None for public instances
- API key for private instances

**Rate limits**: Configurable (default: 10 requests/minute)

### Azure AI Translator

**Provider name**: `azuretranslator`

**Features**:
- High-quality neural machine translation from Microsoft
- Supports 100+ languages
- Auto-detect source language
- Batch translation support (up to 100 text elements)
- Enterprise-grade security and compliance
- Regional deployment options
- Excellent performance and reliability

**Requirements**:
- Azure subscription
- Azure Cognitive Services - Translator resource
- Subscription key (Ocp-Apim-Subscription-Key)
- Optional: Region specification for multi-service resources

**Rate limits**: Configurable (default: 100 requests/minute, varies by tier)

**Pricing**:
- Free tier: Up to 2M characters/month
- Pay-as-you-go: $10 per million characters
- Volume discounts available

**Setup**:
```bash
# Create Translator resource in Azure Portal
# Navigate to: Azure Portal → Create Resource → Translator

# Get your API key and region
# In Azure Portal: Translator resource → Keys and Endpoint

# Set environment variable
export LRM_AZURETRANSLATOR_API_KEY="your-subscription-key"

# Or configure in lrm.json
lrm config set-api-key --provider azuretranslator --key "your-subscription-key"
```

### Ollama (Local LLM)

**Provider name**: `ollama`

**Features**:
- Runs locally on your machine - no API key needed
- Supports various open-source models (Llama, Mistral, Phi, etc.)
- Complete privacy - data never leaves your machine
- Customizable models and prompts
- Supports 100+ languages (model-dependent)

**Requirements**:
- Ollama installed and running (https://ollama.ai)
- At least one model downloaded (e.g., `ollama pull llama3.2`)
- Default endpoint: http://localhost:11434

**Rate limits**: Configurable (default: 10 requests/minute)

**Setup**:
```bash
# Install Ollama
# Visit https://ollama.ai for installation instructions

# Pull a model
ollama pull llama3.2

# Ollama is now ready to use with LocalizationManager
lrm translate --only-missing --provider ollama
```

### OpenAI GPT

**Provider name**: `openai`

**Features**:
- High-quality translations with GPT-4 and GPT-3.5-turbo
- Context-aware translations
- Supports 100+ languages
- Customizable models and prompts
- Excellent handling of technical terminology

**Requirements**:
- OpenAI API account
- API key from https://platform.openai.com/api-keys

**Rate limits**: Configurable (default: 60 requests/minute)

**Cost**: Pay-per-use based on tokens. GPT-4o-mini is recommended for cost-effective translations.

### Anthropic Claude

**Provider name**: `claude`

**Features**:
- Excellent translation quality
- Strong understanding of context and nuance
- Supports 100+ languages
- Customizable models and prompts
- Good at preserving tone and style

**Requirements**:
- Anthropic API account
- API key from https://console.anthropic.com/

**Rate limits**: Configurable (default: 50 requests/minute)

**Cost**: Pay-per-use based on tokens. Claude 3.5 Sonnet offers excellent quality/cost balance.

### Azure OpenAI

**Provider name**: `azureopenai`

**Features**:
- Enterprise-grade security and compliance
- Same GPT models as OpenAI
- Region-specific deployments
- Integration with Azure ecosystem
- Customizable models and prompts

**Requirements**:
- Azure subscription
- Azure OpenAI resource created
- Deployment created in Azure Portal
- API key and endpoint URL

**Rate limits**: Configurable (default: 60 requests/minute)

**Setup**:
1. Create Azure OpenAI resource in Azure Portal
2. Deploy a model (e.g., gpt-4, gpt-35-turbo)
3. Get the endpoint URL and API key
4. Configure in lrm.json or environment variables

### Lingva Translate (Free)

**Provider name**: `lingva`

**Features**:
- **Free** - No API key required
- Uses Google Translate quality via open-source proxy
- Multiple public instances available
- Supports 100+ languages
- Privacy-focused (no tracking)

**Requirements**:
- None - works out of the box

**Rate limits**: Configurable (default: 30 requests/minute)

**Public Instances**:
- `https://lingva.ml` (default)
- `https://translate.plausibility.cloud`
- `https://lingva.lunar.icu`
- `https://translate.projectsegfau.lt`

**Setup**:
```bash
# Just use it - no configuration needed!
lrm translate --only-missing --provider lingva

# Use a specific instance (in lrm.json)
{
  "Translation": {
    "AIProviders": {
      "Lingva": {
        "InstanceUrl": "https://translate.plausibility.cloud",
        "RateLimitPerMinute": 30
      }
    }
  }
}
```

**Note**: Lingva depends on public instances. If the default instance is down, configure an alternative instance URL.

### MyMemory (Free)

**Provider name**: `mymemory`

**Features**:
- **Free** - No API key required for anonymous usage
- Simple REST API
- Supports most common languages
- Returns translation confidence scores

**Requirements**:
- None - works out of the box

**Limitations**:
- 5,000 characters/day (anonymous)
- 500 bytes max per request

**Rate limits**: Configurable (default: 20 requests/minute)

**Setup**:
```bash
# Just use it - no configuration needed!
lrm translate --only-missing --provider mymemory

# Configure rate limit (in lrm.json)
{
  "Translation": {
    "AIProviders": {
      "MyMemory": {
        "RateLimitPerMinute": 20
      }
    }
  }
}
```

**Note**: MyMemory has a daily character limit. For higher volume, consider using Lingva or a paid provider.

## Configuration

### API Key Priority

API keys are resolved using a 3-tier priority system:

1. **Environment Variables** (highest priority)
   - `LRM_GOOGLE_API_KEY`
   - `LRM_DEEPL_API_KEY`
   - `LRM_LIBRETRANSLATE_API_KEY`
   - `LRM_AZURETRANSLATOR_API_KEY`
   - `LRM_OPENAI_API_KEY`
   - `LRM_CLAUDE_API_KEY`
   - `LRM_AZUREOPENAI_API_KEY`

2. **Secure Credential Store** (optional)
   - Encrypted storage in user profile
   - Use `lrm config set-api-key` to store
   - Enable with `UseSecureCredentialStore: true` in config

3. **Configuration File** (lowest priority)
   - Plain text in `lrm.json`
   - ⚠️ **WARNING**: Do not commit API keys to version control!

### Environment Variables (Recommended for CI/CD)

**Linux/macOS**:
```bash
export LRM_GOOGLE_API_KEY="your-google-api-key"
export LRM_DEEPL_API_KEY="your-deepl-api-key"
export LRM_LIBRETRANSLATE_API_KEY="your-libretranslate-api-key"
export LRM_AZURETRANSLATOR_API_KEY="your-azure-translator-key"
export LRM_OPENAI_API_KEY="your-openai-api-key"
export LRM_CLAUDE_API_KEY="your-claude-api-key"
export LRM_AZUREOPENAI_API_KEY="your-azure-openai-api-key"
```

**Windows PowerShell**:
```powershell
$env:LRM_GOOGLE_API_KEY="your-google-api-key"
$env:LRM_DEEPL_API_KEY="your-deepl-api-key"
$env:LRM_LIBRETRANSLATE_API_KEY="your-libretranslate-api-key"
$env:LRM_AZURETRANSLATOR_API_KEY="your-azure-translator-key"
$env:LRM_OPENAI_API_KEY="your-openai-api-key"
$env:LRM_CLAUDE_API_KEY="your-claude-api-key"
$env:LRM_AZUREOPENAI_API_KEY="your-azure-openai-api-key"
```

**Windows CMD**:
```cmd
set LRM_GOOGLE_API_KEY=your-google-api-key
set LRM_DEEPL_API_KEY=your-deepl-api-key
set LRM_LIBRETRANSLATE_API_KEY=your-libretranslate-api-key
set LRM_AZURETRANSLATOR_API_KEY=your-azure-translator-key
set LRM_OPENAI_API_KEY=your-openai-api-key
set LRM_CLAUDE_API_KEY=your-claude-api-key
set LRM_AZUREOPENAI_API_KEY=your-azure-openai-api-key
```

### Configuration File

Create or update `lrm.json` in your resource directory:

```json
{
  "Translation": {
    "DefaultProvider": "google",
    "MaxRetries": 5,
    "TimeoutSeconds": 30,
    "BatchSize": 50,
    "MaxParallelLanguages": 4,
    "Formality": { "*": "less" },
    "ContextMode": "auto",
    "ContextFile": "lrm-context.json",
    "GlossaryFile": "lrm-glossary.json",
    "UseSecureCredentialStore": false,
    "ApiKeys": {
      "Google": "your-google-api-key",
      "DeepL": "your-deepl-api-key",
      "LibreTranslate": "your-libretranslate-api-key",
      "AzureTranslator": "your-azure-translator-key",
      "OpenAI": "your-openai-api-key",
      "Claude": "your-claude-api-key",
      "AzureOpenAI": "your-azure-openai-api-key"
    },
    "AIProviders": {
      "Ollama": {
        "ApiUrl": "http://localhost:11434",
        "Model": "llama3.2",
        "CustomSystemPrompt": null,
        "RateLimitPerMinute": 10
      },
      "OpenAI": {
        "Model": "gpt-4o-mini",
        "CustomSystemPrompt": null,
        "RateLimitPerMinute": 60
      },
      "Claude": {
        "Model": "claude-3-5-sonnet-20241022",
        "CustomSystemPrompt": null,
        "RateLimitPerMinute": 50
      },
      "AzureOpenAI": {
        "Endpoint": "https://your-resource.openai.azure.com",
        "DeploymentName": "gpt-4",
        "CustomSystemPrompt": null,
        "RateLimitPerMinute": 60
      },
      "AzureTranslator": {
        "Region": "eastus",
        "Endpoint": "https://api.cognitive.microsofttranslator.com",
        "RateLimitPerMinute": 100
      },
      "Lingva": {
        "InstanceUrl": "https://lingva.ml",
        "RateLimitPerMinute": 30
      },
      "MyMemory": {
        "RateLimitPerMinute": 20
      },
      "DeepL": {
        "RateLimitPerMinute": 300
      }
    }
  }
}
```

**Translation run settings**:
- `BatchSize`: Texts per request (default 50, DeepL's maximum). Files are saved after every batch
- `MaxParallelLanguages`: Target languages translated at the same time (default 4)
- `Formality`: Formality per target language (`less`, `more`, `default`); `"*"` applies to all others. See [Formality](#formality)
- `ContextMode`: `auto`, `always`, `file` or `off`. See [Context](#context)
- `ContextFile` / `GlossaryFile`: Project files, relative to `lrm.json`. By default `lrm-context.json` and `lrm-glossary.json` are used when they exist next to `lrm.json` or in the resource path

**AI Provider Settings Explained**:
- `ApiUrl` (Ollama only): The endpoint URL for your Ollama instance
- `Model`: The model to use for translations (can be customized per provider)
- `CustomSystemPrompt`: Override the default translation prompt with your own
- `RateLimitPerMinute`: Maximum requests per minute to avoid rate limiting
- `Endpoint` (Azure only): Your Azure OpenAI endpoint URL
- `DeploymentName` (Azure only): The deployment name in Azure Portal

⚠️ **IMPORTANT**: If you add API keys to `lrm.json`, add the file to `.gitignore` to prevent committing secrets to version control!

### Secure Credential Store (Optional)

Store API keys in an encrypted credential store:

```bash
# Store an API key
lrm config set-api-key --provider google --key "your-api-key"

# Check where an API key is configured
lrm config get-api-key --provider google

# Delete an API key from secure store
lrm config delete-api-key --provider google

# List all providers and their configuration status
lrm config list-providers
```

The secure credential store uses AES-256 encryption with machine-specific keys. Keys are stored in:
- **Linux**: `~/.local/share/LocalizationManager/credentials.json`
- **Windows**: `%LOCALAPPDATA%\LocalizationManager\credentials.json`

To enable the secure credential store, set `UseSecureCredentialStore: true` in your `lrm.json`.

## Commands

### Translate Command

```bash
lrm translate [KEY] [OPTIONS]
```

**Arguments**:
- `KEY`: Optional key pattern with wildcard support (e.g., `Error*`, `Button_*`). Default: all keys.

**Options**:
- `--provider <PROVIDER>`: Translation provider (google, deepl, libretranslate, azuretranslator, ollama, openai, claude, azureopenai, lingva, mymemory)
  - Default: From config or `google`
- `--source-language <LANG>`: Source language code (e.g., `en`, `fr`, or `default`)
  - Default: `DefaultLanguageCode` from lrm.json, otherwise auto-detect
  - Glossaries need an explicit source language
- `--target-languages <LANGS>`: Comma-separated target languages (e.g., `fr,de,es`)
  - Default: All non-default languages found in resource files
  - Android/iOS: a requested language without a file yet (`values-el/`, `el.lproj/`) is created
- `--overwrite`: Re-translate texts that already have a translation
- `--only-missing`: Only translate missing or empty texts. This is the default; the flag is kept for compatibility (cannot be combined with `--overwrite`)
- `--dry-run`: Count texts, characters and requests per language. No API calls, nothing saved, no API key needed
- `--files <PATTERNS>`: Android/iOS: resource files to translate, comma-separated names or globs (`strings.xml,plurals.xml`, `*.xml`, `all`)
- `--batch-size <SIZE>`: Texts per request (default: 50 or `Translation.BatchSize`; DeepL maximum is 50)
- `--parallel <N>`: Target languages translated at the same time (default: 4 or `Translation.MaxParallelLanguages`)
- `--formality <VALUE>`: `less`, `more` or `default` for all target languages (overrides `Translation.Formality`)
- `--context-mode <MODE>`: `auto` (default), `always`, `file` or `off` (see [Context](#context))
- `--context-file <PATH>`: Project context file (default: `lrm-context.json`)
- `--glossary-file <PATH>`: Glossary file (default: `lrm-glossary.json`)
- `--no-cache`: Disable translation cache
- `--no-backup`: Skip the backup taken before a file is first written
- `-p, --path <PATH>`: Path to Resources folder (Android: the `res/` folder, a module, or the project root)
- `--config-file <PATH>`: Path to configuration file
- `-f, --format <FORMAT>`: Output format (table, json, simple). JSON prints a per-language summary and the list of failed texts

**Exit codes**: `0` all texts translated and written; `1` errors, or texts that failed the placeholder check.

### Usage Command

```bash
lrm usage [--provider deepl] [--format json]
```

Shows the DeepL account's character usage and limit for the current billing period. The API
reports this for free; it does not use quota.

### Config Commands

#### Set API Key

```bash
lrm config set-api-key --provider <PROVIDER> --key <KEY>
```

Store an API key in the secure credential store.

**Options**:
- `-p, --provider <PROVIDER>`: Provider name (google, deepl, libretranslate, openai, claude, azureopenai)
- `-k, --key <KEY>`: API key to store

#### Get API Key

```bash
lrm config get-api-key --provider <PROVIDER>
```

Check where an API key is configured from.

**Options**:
- `--provider <PROVIDER>`: Provider name

#### Delete API Key

```bash
lrm config delete-api-key --provider <PROVIDER>
```

Delete an API key from the secure credential store.

**Options**:
- `-p, --provider <PROVIDER>`: Provider name

#### List Providers

```bash
lrm config list-providers
```

List all translation providers and their configuration status.

## Translation Safety

Existing translations are never overwritten unless you ask for it:

- By default only missing or empty texts are translated. Rerunning the same command after an
  interruption (Ctrl+C, crash, quota exhausted) therefore resumes where it stopped.
- `--overwrite` re-translates texts that already have a translation.
- Files are written after every batch (temporary file + rename, so a file is never half
  written). A backup of each target file is taken before its first write (`--no-backup` to skip).
- Texts whose placeholders were changed by the provider are listed and not written.
- `--dry-run` shows what would be sent without calling the API.

```bash
# Translate everything that is missing (safe; also resumes an interrupted run)
lrm translate --target-languages es

# Re-translate specific keys
lrm translate "Welcome*" --target-languages es --overwrite
```

> In earlier versions, `lrm translate` without `--only-missing` or a KEY pattern stopped with an
> error, and a KEY pattern overwrote existing translations after a confirmation prompt.

## Examples

### Basic Translation

Translate missing texts to all target languages:
```bash
lrm translate
```

### Translate Specific Keys

Translate keys matching a pattern:
```bash
# Translate all error messages
lrm translate "Error*"

# Translate all button labels
lrm translate "Button_*"
```

### Specify Target Languages

Translate to specific languages:
```bash
lrm translate --only-missing --target-languages fr,de,es
```

### Use Specific Provider

Use DeepL for highest quality:
```bash
lrm translate --only-missing --provider deepl
```

Use Ollama for local, private translations:
```bash
lrm translate --only-missing --provider ollama
```

Use OpenAI GPT for high-quality AI translations:
```bash
lrm translate --only-missing --provider openai
```

Use Claude for nuanced, context-aware translations:
```bash
lrm translate --only-missing --provider claude
```

Use Azure OpenAI for enterprise deployments:
```bash
lrm translate --only-missing --provider azureopenai
```

Use Lingva for free Google-quality translations (no API key needed):
```bash
lrm translate --only-missing --provider lingva
```

Use MyMemory for free translations (5K chars/day, no API key needed):
```bash
lrm translate --only-missing --provider mymemory
```

### Only Translate Missing Values

Missing translations are filled by default (and an interrupted run resumes):
```bash
lrm translate
```

### Re-translate Existing Values

```bash
lrm translate "Onboarding*" --overwrite
```

### Estimate Cost (Dry Run)

Count texts, characters and requests per language without calling the API:
```bash
lrm translate --provider deepl --dry-run
lrm usage   # DeepL characters used / limit this billing period
```

### Specify Source Language

Explicitly set source language:
```bash
lrm translate --source-language en --target-languages fr,de
```

### Batch Processing

Texts per request and parallel languages:
```bash
lrm translate --batch-size 50 --parallel 4
```

### Disable Cache

Force fresh translations:
```bash
lrm translate --no-cache
```

### Combined Example

```bash
lrm translate "Welcome*" \
  --provider deepl \
  --source-language en \
  --target-languages fr,de,es,it \
  --dry-run
```

## Translation Cache

The translation cache stores previously translated text to reduce API costs and improve performance.

### Cache Location

- **Linux**: `~/.local/share/LocalizationManager/translation_cache.db`
- **Windows**: `%LOCALAPPDATA%\LocalizationManager\translation_cache.db`

### Cache Behavior

- **Expiration**: 30 days
- **Format**: SQLite database
- **Key**: SHA-256 hash of (provider + source text + source language + target language)
- **Thread-safe**: Multiple instances can safely access the cache

### Cache Management

The cache is automatically managed:
- Old entries (>30 days) are removed on startup
- Cache can be disabled with `--no-cache` flag
- Cache is provider-specific (Google translations won't be used for DeepL requests)

### Manual Cache Management

To clear the cache manually, delete the cache file:

**Linux**:
```bash
rm ~/.local/share/LocalizationManager/translation_cache.db
```

**Windows PowerShell**:
```powershell
Remove-Item "$env:LOCALAPPDATA\LocalizationManager\translation_cache.db"
```

## Troubleshooting

### "Provider not configured" Error

**Problem**: No API key found for the provider.

**Solution**:
1. Check which providers are configured:
   ```bash
   lrm config list-providers
   ```

2. Set API key using one of these methods:
   ```bash
   # Environment variable (recommended)
   export LRM_GOOGLE_API_KEY="your-key"

   # Secure store
   lrm config set-api-key --provider google --key "your-key"

   # Config file
   # Add to lrm.json (see Configuration section)
   ```

### "Rate limit exceeded" Error

**Problem**: Too many requests to the translation API.

With DeepL, rate limits (HTTP 429) and overload (HTTP 503, 529) are retried automatically:
the same batch is sent again after the `Retry-After` time DeepL asks for, or else after an
exponential backoff with jitter (about 2 s, 4 s, 8 s, … plus up to 2 s, at most 2 minutes per
wait). The error appears only when a batch still fails after `Translation.MaxRetries` retries
(default 5). Everything translated until then is saved; rerun the same command to continue.

**Solution**:
1. Wait a few minutes and rerun the same command (it resumes with the missing texts)
2. Allow more retries: `"Translation": { "MaxRetries": 10 }`
3. Translate fewer languages at once: `--parallel 1`
4. Use caching (enabled by default)
5. Upgrade your API plan for higher limits

### "Authentication failed" Error

**Problem**: Invalid or expired API key.

**Solution**:
1. Verify your API key is correct
2. Check API key status in provider dashboard
3. Regenerate API key if needed
4. Update the key in your configuration

### "Quota exceeded" Error

**Problem**: API usage quota exhausted. For a "No glossary for en → sv" warning, see
[Glossary](#glossary): DeepL uses the same error for its limit on the number of glossaries.

**Solution**:
1. Check your API usage in provider dashboard
2. Wait for quota to reset (usually monthly)
3. Upgrade to a higher tier plan
4. Use caching to reduce API calls

### "Target language not supported" Error

**Problem**: Provider doesn't support the target language.

**Solution**:
1. Check provider's supported languages
2. Use a different provider
3. Remove unsupported languages from `--target-languages`

### Translations are Incorrect

**Problem**: Translation quality is poor.

**Solution**:
1. Try a different provider (DeepL often has highest quality)
2. Provide source language explicitly: `--source-language en`
3. Add context to resource keys (comments help future manual review)
4. Review and manually correct critical translations

### Cache Not Working

**Problem**: Same translations are being fetched repeatedly.

**Solution**:
1. Ensure cache is enabled (don't use `--no-cache`)
2. Check cache file exists and is writable
3. Verify file permissions on cache directory
4. Check disk space

### Cross-Platform Issues

**Problem**: Commands work on Linux but not Windows (or vice versa).

**Solution**:
1. Check file paths use correct separators
2. Verify environment variables are set correctly for your OS
3. Ensure cache directory is accessible
4. Check file permissions (Linux) or security settings (Windows)

## Plural Translation Support

LRM supports translating plural forms for both standard JSON and i18next formats. Plural keys are detected automatically and all forms are translated together.

### Supported Plural Formats

#### Standard JSON (CLDR Objects)

In standard JSON format, plurals use the `_plural` marker with CLDR form keys:

```json
{
  "itemCount": {
    "_plural": true,
    "zero": "No items",
    "one": "{0} item",
    "two": "{0} items",
    "few": "{0} items",
    "many": "{0} items",
    "other": "{0} items"
  }
}
```

LRM detects these automatically and translates all plural forms together for consistency.

#### i18next Format (Suffix Keys)

In i18next format, plurals use suffixes (`_one`, `_other`, etc.):

```json
{
  "items_zero": "No items",
  "items_one": "{{count}} item",
  "items_other": "{{count}} items"
}
```

When translating, LRM:
1. Groups related plural keys together (e.g., `items_one`, `items_other`)
2. Translates all forms for each key
3. Preserves the suffix structure in the output

### CLDR Plural Forms

LRM supports all six CLDR plural categories:

| Form | Description | Example Languages |
|------|-------------|-------------------|
| `zero` | Zero quantity | Arabic, Latvian |
| `one` | Singular | English, German, Spanish |
| `two` | Dual | Arabic, Hebrew, Slovenian |
| `few` | Paucal (few) | Russian, Polish, Czech |
| `many` | Many | Russian, Polish, Arabic |
| `other` | General plural | All languages (required) |

**Note:** Most languages only use a subset of these forms. English uses only `one` and `other`, while Russian uses `one`, `few`, `many`, and `other`.

### Quantities per Target Language

When translating plurals (JSON, i18next, Android `<plurals>`, iOS `.stringsdict`), LRM writes the
quantities the **target** language needs according to CLDR, not the source's:

| Language | Quantities |
|----------|------------|
| el, de, en, nl, sv, … | `one`, `other` |
| es, fr, it, pt, ca | `one`, `many`, `other` |
| ru, uk, pl, cs, sk, lt | `one`, `few`, `many`, `other` |
| ro, hr, sr, bs | `one`, `few`, `other` |
| ar, cy | `zero`, `one`, `two`, `few`, `many`, `other` |
| ja, zh, ko, vi, th, id | `other` |

- A quantity the source does not have (e.g. `many` for Spanish) is translated from the source's `other` text.
- Quantities the target language does not use (e.g. `few` in a German file) are removed.
- On reruns, only missing quantities are translated.
- In French, Brazilian Portuguese, Hindi and a few others, `one` is also used for **0**. If the
  source `one` text has no number placeholder ("One task left"), LRM prints a warning because
  "0" would be shown as "one task".
- All quantities of one key are sent in the same request.
- Unknown languages keep the source's quantities; PO files keep their `msgid`/`msgid_plural` forms.

### Translation Examples

**Translating plurals to French:**
```bash
# Standard JSON
lrm translate "itemCount" --target-languages fr --provider google

# i18next format
lrm translate "items*" --target-languages fr --provider google
```

**Translating all missing plurals:**
```bash
lrm translate --only-missing --target-languages fr,de,es
```

### Configuration for Plurals

Configure plural format in `lrm.json`:

```json
{
  "ResourceFormat": "json",
  "Json": {
    "PluralFormat": "cldr",
    "I18nextCompatible": false
  }
}
```

**Options:**
- `PluralFormat`: `"cldr"` (CLDR forms) or `"simple"` (singular/plural only)
- `I18nextCompatible`: `true` for i18next suffix format (`_one`, `_other`)

See [Configuration Guide](CONFIGURATION.md#json) for complete JSON configuration options.

## Large Translation Jobs (DeepL, Android)

A typical job: an Android app with ~800 texts in nine files under `app/src/main/res/values/`,
translated into Greek, German, Spanish and French with DeepL.

### 1. Set up once

```bash
# API key: stored encrypted, never printed in logs or errors
lrm config set-api-key --provider deepl --key "your-deepl-key"
```

`lrm.json` next to `res/` (or in the project root with `--path`):

```json
{
  "ResourceFormat": "android",
  "DefaultLanguageCode": "en",
  "Translation": {
    "DefaultProvider": "deepl",
    "Formality": { "*": "less" }
  }
}
```

`lrm-context.json` (optional, see [Context](#context)):

```json
{
  "project": "TaskRhythm is a friendly daily planner and habit tracker. Informal tone.",
  "keys": {
    "pro_prompt": "Asks whether the user is an experienced (power) user of the app",
    "today": "Tab title: the tasks planned for today"
  }
}
```

`lrm-glossary.json` (optional, see [Glossary](#glossary)):

```json
{
  "doNotTranslate": ["TaskRhythm", "Focus Mode"],
  "terms": {
    "de": { "streak": "Serie" },
    "el": { "streak": "σερί" }
  }
}
```

### 2. Check the cost

```bash
lrm translate --path app/src/main/res --files all --target-languages el,de,es,fr --dry-run
lrm usage
```

### 3. Translate

```bash
lrm translate --path app/src/main/res --files all --target-languages el,de,es,fr
```

What happens:

- **Batching**: up to 50 texts per DeepL request; the four languages run in parallel
  (`--parallel`, `Translation.MaxParallelLanguages`). The rate limiter counts requests, not texts.
- **Saving as it goes**: every target file is written after each batch (temporary file + rename).
  Stop it, lose the network, or run out of quota: rerun the same command and it continues with
  the texts that are still missing (`--overwrite` re-translates everything).
- **Rate limits**: a batch rejected with HTTP 429, 503 or 529 is retried, honouring `Retry-After`
  when DeepL sends it and otherwise with exponential backoff plus jitter, up to
  `Translation.MaxRetries` times (default 5). Only then does the run stop, with everything done so
  far saved.
- **Progress**: one line per language with texts done/total, characters sent, requests and ETA.
  When output is redirected, plain progress lines go to stderr.
- **Several files**: `--files` takes names or globs (`strings.xml,plurals.xml`, `*.xml`, `all`).
  Files without strings (colors.xml, dimens.xml) are ignored; missing target files are created.
- **New languages**: a requested language without a file yet is created next to the source:
  `values-it/strings.xml` (Android), `it.lproj/Localizable.strings` (iOS),
  `WebStrings.it.resx` (resx), `strings.it.json` (JSON) or `it.json` (i18next, when the source
  file is named after its language, e.g. `en.json`).
- **resx layout**: written `.resx` files keep their layout, so a translation run only adds
  lines to the diff. Unchanged entries stay byte for byte (line endings and byte-order mark
  too), and new `<data>` entries follow the file's style: one line
  (`<data name="k" xml:space="preserve"><value>…</value></data>`) or `<value>` on its own line,
  with the same indentation. A new or still empty target file copies the source file's header
  block and entry style.

### Non-translatable texts

Never sent for translation, and never created in a target file:

- `translatable="false"` on `<string>`, `<plurals>` or `<string-array>`
- `tools:ignore="MissingTranslation"`
- every string in `donottranslate.xml`

An entry a translation already has for one of them is a deliberate per-language override and is
left exactly as it is, for example a date pattern with a different word order:

```xml
<!-- values/strings_date_patterns.xml -->
<string name="card_due_date_pattern" translatable="false">MMM d</string>

<!-- values-it/strings_date_patterns.xml: kept as is -->
<string name="card_due_date_pattern" tools:ignore="Untranslatable">d MMM</string>
```

A target file that holds only such overrides is not rewritten at all.

Formats without `translatable="false"` (resx, JSON, iOS) mark keys in one of two ways, and
Android can use them too:

- `Translation.DoNotTranslateKeys` in `lrm.json`: key names or globs with `*` and `?`
  (case-insensitive), e.g. java.time date patterns that must not become Swedish words:

  ```json
  "Translation": { "DoNotTranslateKeys": ["date_*", "*_pattern"] }
  ```

- the word `notranslate` in the key's comment (`<comment>notranslate</comment>` in a .resx,
  also `NoTranslate: java.time pattern` or `[notranslate]`). Other words containing it, such as
  "no translation memory", do not count.

Such keys are counted as non-translatable and handled like the Android ones above: not sent, not
created in a target file, and an existing target entry is left alone.

### Placeholders

Placeholders are protected and verified:

- format specifiers: `%1$s`, `%d`, `%.1f`, `%%`, `%@`
- `{0}`, `{name}`, `{{name}}`, `${name}`
- line breaks and tabs, literal escapes (`\n`, `\'`, `\uXXXX`)
- XML entities (`&amp;`)
- inline HTML tags (`<b>`, `<a href="…">`)
- whole `<xliff:g>…</xliff:g>` elements
- `doNotTranslate` glossary terms

Text glued to a format specifier or brace placeholder belongs to it, because translating or
dropping it changes the meaning: unit letters and a percent sign after it (`%1$ds` for seconds,
`%1$dpx`, `%1$d%`, `%1$d%%`) and a symbol before it (`#%1$d`, `#{0}`, `$%1$s`). `%1$d days`
keeps only `%1$d`, since the space separates it.

With DeepL each of them is sent wrapped in `<x>…</x>` with `tag_handling=xml` and
`ignore_tags=x`. After translation every placeholder of the source must appear in the result
exactly as often, with the same glued text. That catches, for example:

| Source | Translation | Reported |
|--------|-------------|----------|
| `%1$d days` | `%1$de giorni` | `'%1$d' became '%1$de'` (a letter glued on) |
| `(%1$ds)` | `(%1$d giorni)` | `'%1$ds' became '%1$d'` (the unit changed) |
| `#{0}` | `{0}` | `'#{0}' became '{0}'` |

Letters count as glued only in scripts that separate words with spaces (Latin, Greek, Cyrillic);
in Chinese or Japanese a character right after a number is normal.

A text that fails the check is sent once more **on its own** (DeepL loses ignored tags more often
in large batches), with stronger protection: the spaces next to each placeholder go inside its
tag (`<x>%1$d </x>days left`), so DeepL cannot glue a word onto the placeholder (`%1$da`,
`{0}t`). After the retry such a space is dropped where the translation does not need it: at the
start or end of the text, next to a space the translation already has, and before punctuation.
If it still fails, it is **not written**: it is listed by key at the end
(and under `failures` with `--format json`), and the command exits with 1; rerun to try it
again. Failed translations are not cached. Texts that consist only of placeholders
(`%1$d / %2$d`) are copied without an API call.

### Possibly untranslated texts

After the run, texts whose translation equals the source (ignoring placeholders, `doNotTranslate`
terms, case and spacing) are listed by key as **possibly untranslated**, for example `paused`,
`late` or `invited · expires %1$s` coming back in English. They are written (a brand name or
"OK" can be right as is), but worth a look; with `--format json` they are under
`possiblyUntranslated`. Texts of a single character and same-language targets (`en` → `en-GB`)
are not reported.

### Whitespace

Machine translation tends to collapse double spaces, use non-breaking spaces and trim the ends.
The source's whitespace is written back:

- at the start and end of the text (`" Next "` stays `" Nästa "`)
- around separators that stand alone (`·`, `|`, `—`, `•`) and around placeholders, when the
  translation kept the same separator or placeholder with whitespace on that side:
  `Today  ·  %1$s` → `Idag  ·  %1$s`, not `Idag · %1$s`

Whitespace the translation chose itself is kept: other words, another separator
(`Saved  ·  {0}` → `Sparat • {0}`), or its own typography such as the narrow space before a
French colon.

### Android escaping

Written files are valid for aapt2:

- `'` → `\'`, `"` → `\"`, `\` → `\\`, line break → `\n`, tab → `\t`: an unescaped `'` or `"`
  is never written, inside inline markup either
- when the translation file already uses typographic quotes (`’`, `“ ”`, `« »` or `„ “`),
  straight quotes in new translations are converted to that style instead
  (`L'app è "pronta"` → `L’app è “pronta”`); placeholders and tag attributes are not touched
- a leading `@` or `?` is escaped (`\@`, `\?`), elsewhere they are left alone
- leading, trailing and repeated spaces are written as `\u0020`, except in strings written as
  one double-quoted string (`", "`, `"Today  ·  %1$s"`): that form is kept, in existing
  translations and for translations of a quoted source string, with spaces and `'` as they are
  inside the quotes and only `"`, `\`, line breaks and tabs escaped
- inline markup (`<b>`, `<xliff:g>`) stays markup; `xmlns:xliff` / `xmlns:tools` are declared
  only when an entry in that file uses them
- `tools:ignore` of a source string is a lint setting for the source file and is not copied into
  translations (`tools:ignore` already in a translation is kept)

### Context

DeepL's `context` parameter (not billed) makes short, ambiguous labels translate correctly
("Skip" as a button, "Today" as a tab title). The context of a text is built from:

1. the `project` description of the context file
2. the resource file name
3. the key name (`onboarding_skip` → "onboarding skip")
4. the XML comment directly above the string
5. the text's entry in the context file's `keys`

DeepL applies one context to a whole request, so per-string context costs one request per
string. `--context-mode` / `Translation.ContextMode`:

| Mode | Behaviour |
|------|-----------|
| `auto` (default) | Texts of up to 4 words, texts with a comment or a context-file entry, and plurals get their own request with full context; other texts are batched with the shared project/file context |
| `always` | Every text gets its own request with full context (best quality, most requests) |
| `file` | Only the shared project/file context, maximum batching (fewest requests) |
| `off` | No context |

`--dry-run` shows how many requests each mode needs.

### Formality

`Translation.Formality` sets the tone per target language: `less`, `more` or `default`. Use `"*"`
for every language not listed; `--formality` overrides it for one run:

```json
"Formality": { "*": "less", "fr": "more" }
```

`less`/`more` are sent as DeepL's `prefer_less`/`prefer_more`. They apply where DeepL supports
formality (German, Spanish, French, …) and are ignored for languages without it (e.g. Greek)
instead of failing the request.

### Glossary

`lrm-glossary.json` (or `Translation.GlossaryFile` / `--glossary-file`):

- `doNotTranslate`: product and feature names kept verbatim in every language. They are
  protected like placeholders (wrapped in the ignored `<x>` tag for DeepL, restored after), so
  this works with every provider. A text in which DeepL still drops or duplicates a term ("Pro
  is needed to …") is retried on its own and, if that fails too, reported by key and not
  written.
- `terms`: per target language, source term → target term. With DeepL, a glossary is created for
  each language pair and used for the run. Its name is `lrm-<source>-<target>-<hash of the terms>`
  with DeepL's glossary languages (`en-US` → `en`, `sv-SE` → `sv`), so every run with unchanged
  terms reuses the same glossary and an edited term list creates a new one. Glossaries need a
  source language (`--source-language` or `DefaultLanguageCode`).

DeepL keeps a limited number of glossaries per account and answers a refused glossary with
"quota exceeded" (HTTP 456) whether the glossary count or the character limit was hit. lrm asks
DeepL which one it is, translates without the glossary, and says so:

- **glossary count**: the warning gives the number of glossaries on the account and how many lrm
  created. Delete the ones no longer used:

  ```bash
  lrm glossary list               # every glossary: in use / unused / not lrm
  lrm glossary prune --dry-run    # what would be deleted
  lrm glossary prune              # delete lrm glossaries the glossary file no longer uses
  lrm glossary prune --all        # delete every lrm glossary (recreated on the next run)
  ```

  `prune` deletes only glossaries whose name starts with `lrm-` and that the current
  `lrm-glossary.json` does not produce (older term lists, removed languages); glossaries made
  elsewhere are never touched. If several projects share one DeepL key, a glossary another
  project uses is recreated on that project's next run.
- **characters**: the character limit of the billing period is reached (`lrm usage` shows it);
  wait for the next period or upgrade the plan.

### Reusing translations from another resource set

An Android app and its web front end (`.resx`) often share many texts. `--reuse-from <folder>`
fills a missing text from the other set's existing translation of the **identical** source
text, without a request, so only new texts cost characters:

```bash
lrm translate --path app/src/main/res --files all --target-languages sv \
  --reuse-from ../web/Resources
```

- any format: the folder's format is detected (all files for Android/iOS); repeat the option for
  several folders
- the target language matches exactly, otherwise by base language (`sv-SE` for `sv`)
- a source text translated differently in several places takes its most common translation
- reused texts pass the same placeholder check and are counted in the summary (`reused` in
  JSON); `--dry-run` leaves them out of the characters to send

## Best Practices

1. **Use Environment Variables for CI/CD**: Never commit API keys to version control
2. **Start with Dry Run**: `--dry-run` shows characters and requests per language; `lrm usage` shows your DeepL quota
3. **Just Rerun**: Runs only translate missing texts, so rerunning resumes an interrupted job
4. **Review Translations**: Machine translation is not perfect - review critical strings
5. **Use DeepL for Quality**: When quality matters, use DeepL
6. **Cache Aggressively**: Let the cache save you money
7. **Set Rate Limits**: Configure appropriate rate limits in config
8. **Monitor Costs**: Track API usage in provider dashboards
9. **Backup First**: Translation commands create backups automatically
10. **Test Thoroughly**: Test translations in your application UI

## Advanced Configuration

### Custom Rate Limits

Configure per-provider rate limits in `lrm.json`:

```json
{
  "Translation": {
    "RateLimits": {
      "Google": {
        "RequestsPerMinute": 100,
        "BurstSize": 10
      },
      "DeepL": {
        "RequestsPerMinute": 20,
        "BurstSize": 5
      }
    }
  }
}
```

### Custom LibreTranslate Instance

Use a self-hosted LibreTranslate instance:

```json
{
  "Translation": {
    "LibreTranslate": {
      "ApiUrl": "https://your-instance.com",
      "ApiKey": "your-api-key"
    }
  }
}
```

### Google Cloud Authentication

For Google Cloud Translation, you can use service account credentials:

1. Download service account JSON key from Google Cloud Console
2. Set environment variable:
   ```bash
   export GOOGLE_APPLICATION_CREDENTIALS="/path/to/service-account.json"
   ```

## Security Considerations

1. **Never Commit API Keys**: Always add `lrm.json` to `.gitignore` if it contains API keys
2. **Use Environment Variables**: Preferred method for production/CI environments
3. **Secure Credential Store**: Optional encrypted storage for local development
4. **Rotate Keys Regularly**: Periodically regenerate API keys
5. **Limit Key Permissions**: Use API keys with minimal required permissions
6. **Monitor Usage**: Set up alerts for unusual API usage
7. **File Permissions**: Ensure cache and credentials files have appropriate permissions

## Support

For issues, feature requests, or questions:
- GitHub Issues: https://github.com/nprotopapas/LocalizationManager/issues
- Documentation: https://github.com/nprotopapas/LocalizationManager/docs

## License

LocalizationManager is licensed under the MIT License. See LICENSE file for details.
