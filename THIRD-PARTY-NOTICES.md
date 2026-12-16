# Third-party notices

The WPF theme styles, color palette catalog, font catalog, and embedded font assets are reused from remicks/RMPCS-Windows with the owner's authorization. Catalogs and styles were retrieved from the current main branch during initial implementation. Original namespace references have been adapted for RustyLlama.

The bundled fonts retain their original names and licenses. See Fonts/OFL-*.txt in the application folder. Font families: Barlow, Rajdhani, Atkinson Hyperlegible, Lato, Poppins, Hind, PT Sans, Oxygen, Outfit, Sora, IBM Plex Sans, Source Sans 3, Montserrat, and Space Grotesk. Fonts/family-font-provenance.json records sources and hashes.

Microsoft.Web.WebView2 SDK is distributed under Microsoft's package license: https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4370.26/License

WebView2 Runtime is supplied by Microsoft separately. llama.cpp/llamafile and model weights are user-provided and subject to their respective licenses; they are not included in RustyLlama.

The official Anthropic C# SDK (NuGet package `Anthropic`, Apache-2.0, https://licenses.nuget.org/Apache-2.0) and the official OpenAI .NET library (NuGet package `OpenAI`, MIT, https://licenses.nuget.org/MIT) are included for optional cloud chat. They are used only when the user adds their own API key; Claude and OpenAI models run on those companies' services under the user's own account and terms.

## Additional shared appearance fonts

Inter Regular and Bold are from [Inter 4.1](https://github.com/rsms/inter/releases/tag/v4.1). Bowlby One, Bungee, Rubik Mono One, Chicle, and Shrikhand use the reviewed font files from SimpLoader VI commit 4daab223. These fonts are distributed under the SIL Open Font License 1.1; their original notices are included in Fonts/OFL-*.txt. The Windows font options use system-installed typography only.