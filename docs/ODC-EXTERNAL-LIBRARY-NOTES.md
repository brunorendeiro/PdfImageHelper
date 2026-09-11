# Regras aprendidas: construir External Libraries .NET para OutSystems ODC

Notas técnicas genéricas, reutilizáveis para o próximo componente ODC —
não específicas do PdfImageHelper. Descobertas na prática, a maior parte
por tentativa e erro real contra um contentor Linux (via Docker), não só
por ler documentação.

## 1. Estrutura básica de uma External Library

- `[OSInterface(Name = "...", Description = "...")]` na interface — o
  `Name` é o identificador único da library no ODC (reusar o nome cria
  uma nova revisão, não um asset novo).
- `[OSAction(Description = "...", ReturnName = "...", ReturnType = ...)]`
  em cada método exposto.
- `[OSParameter(DataType = ..., Description = "...")]` em cada parâmetro
  (incluindo `out`).
- `[OSStructure(Description = "...")]` em structs de retorno customizados,
  com `[OSStructureField(DataType = ..., Description = "...", IsMandatory = ...)]`
  em cada campo.
- Métodos podem devolver um valor diretamente (`Structures.Iban Parse(...)`)
  **ou** usar `out` para múltiplos outputs (`bool TryParse(string value, out Structures.Iban? iban)`).
  Não têm de ser sempre `void` + só `out` — o padrão real da OutSystems
  (visto no template oficial) mistura os dois estilos livremente.
- `.csproj`: `<TargetFrameworks>net8.0;net10.0</TargetFrameworks>` (o SDK
  `OutSystems.ExternalLibraries.SDK` também suporta net6.0 e
  .NETStandard2.0), referenciar `OutSystems.ExternalLibraries.SDK`
  (última versão no momento: 1.5.0).
- Fonte oficial confiável para confirmar a sintaxe exata: os templates
  reais em
  `github.com/OutSystems/OutSystems.ExternalLibraries.SDK-templates`
  (pasta `templates/basic` e `templates/advanced`) — **não confiar cegamente
  em páginas de documentação pública**, algumas não renderizam bem via
  fetch automático; o código-fonte real é mais fiável.

## 2. Fazer upload via MCP `mcp__outsystems__extlib_upload`

- O zip tem de ter o `.dll` + `.deps.json` **na raiz**, sem pasta aninhada.
- Limite da **ferramenta MCP** (`extlib_upload`): **≤ 50 MB depois de
  decodificar o base64** — isto refere-se ao tamanho do próprio ficheiro
  `.zip`, não ao conteúdo descomprimido lá dentro.
- Limite real do **Portal ODC** (upload manual, usado na prática já que o
  `zip_b64` da ferramenta MCP é inviável para payloads grandes — ver
  secção "Erros e fixes" no histórico do projeto): **90 MB** — confirmado
  diretamente na UI do Portal ("Supported file types are ZIP, up to
  90 MB"). Isto dá bem mais margem do que os 50MB assumidos inicialmente.
- `auto_publish=false` (default) deixa a operação pendente de revisão
  manual; `auto_publish=true` publica assim que a geração terminar com
  sucesso.
- Fluxo: `extlib_upload` devolve uma `operation_key` imediatamente → fazer
  poll com `extlib_status` até estado terminal → em caso de erro,
  `extlib_logs` dá o detalhe.

## 3. Compilar para o runtime real do ODC (Linux x64), não para o teu Mac

```bash
dotnet publish -c Release -r linux-x64 --self-contained false -o <pasta>
```

Isto copia automaticamente os assets nativos **RID-específicos** de
pacotes NuGet bem-feitos (ex: SkiaSharp, PDFium via PDFtoImage trazem
`libSkiaSharp.so`/`libpdfium.so` automaticamente) — mas só para pacotes
que seguem a convenção NuGet `runtimes/{rid}/native/`. Nem todos seguem.

## 4. Pacotes NuGet que NÃO trazem binários nativos Linux/macOS — validar sempre

O pacote `Tesseract` (charlesw, wrapper C# para o motor Tesseract OCR) só
traz `.dll` do **Windows**. Nada para Linux nem macOS. Isto só se descobre
a olhar para dentro do `.nupkg` (`unzip -l pacote.nupkg | grep runtime`)
— a página do NuGet e o README não avisam disto claramente.

**Regra geral**: antes de assumir que um pacote funciona no ambiente do
ODC (Linux), verificar sempre:
```bash
find ~/.nuget/packages/<pacote>/<versao> -iname "*.so" -o -iname "*.dylib"
```
Se não aparecer nada, o pacote não é verdadeiramente cross-platform.

## 5. Como testar Linux a sério, sem depender do tenant ODC

Docker resolve isto por completo — não é preciso adivinhar:

```bash
docker run --rm --platform linux/amd64 \
  -v <pasta-publish>:/app -w /app \
  mcr.microsoft.com/dotnet/runtime:8.0 \
  dotnet <nome>.dll
```

`--platform linux/amd64` é importante em Macs Apple Silicon (garante x64
real via emulação, que é o que o ODC realmente usa).

Para obter bibliotecas nativas Linux genuínas de um pacote apt (quando o
NuGet não as traz), instalar num contentor Debian limpo e copiar de lá:

```bash
docker run --rm -v <pasta-saida>:/out debian:bookworm-slim sh -c "
  apt-get update -qq && apt-get install -y -qq <pacote>
  dpkg -L <pacote> | grep '\.so' | xargs -I{} cp -L {} /out/
"
```

## 6. Bibliotecas nativas com dependências transitivas — o problema real

Uma biblioteca nativa (ex: `libleptonica.so`) pode depender de dezenas de
outras (`libjpeg`, `libpng`, `libtiff`, `libcurl`, `libssl`, etc.) que
**não** vêm listadas em lado nenhum do NuGet — só aparecem via `ldd
<ficheiro>.so` dentro de um Linux real.

```bash
ldd caminho/para/biblioteca.so
```//
Qualquer dependência que apareça como `=> not found` tem de ser resolvida
— ou está já instalada no ambiente de destino, ou tem de ser incluída.

Para apanhar a árvore transitiva completa (não só o primeiro nível):

```bash
for lib in lib1.so lib2.so; do ldd "$lib" | awk '{print $3}' | grep '^/'; done | sort -u
```

## 7. `LD_LIBRARY_PATH` definido a partir de C# NÃO funciona

`Environment.SetEnvironmentVariable("LD_LIBRARY_PATH", ...)` chamado
**depois** do processo já ter arrancado **não tem efeito** na resolução
de bibliotecas nativas subsequentes. O dynamic linker do Linux (`ld.so`)
lê `LD_LIBRARY_PATH` muito cedo no arranque do processo, antes do
`main()`/`Main()` correr — mudar a variável de ambiente depois, mesmo que
`getenv()` reflita o novo valor, não reabre a lista de caminhos de
pesquisa já cacheada internamente pelo loader.

**Confirmado experimentalmente**: passar `-e LD_LIBRARY_PATH=...` ao
`docker run` (definido antes do arranque do processo) funciona; definir a
mesma variável dentro do C# no início do `Main` não funciona — dá
exatamente o mesmo erro que sem a variável nenhuma.

## 8. A solução robusta: pré-carregar cada `.so` explicitamente por caminho absoluto

Em vez de confiar em `LD_LIBRARY_PATH` ou na ordem de pesquisa do
sistema, carregar cada dependência nativa manualmente, por caminho
absoluto, com `System.Runtime.InteropServices.NativeLibrary.Load(caminho)`,
**antes** de qualquer chamada à biblioteca que precisa delas. Uma vez que
uma biblioteca com um dado nome (SONAME) está carregada em memória, uma
chamada posterior a `dlopen` por outra biblioteca que dependa dela
encontra-a já residente e não volta a procurar em disco.

Como a ordem de dependências entre dezenas de ficheiros é chata de
calcular à mão, usar um **loop de ponto fixo**: tentar carregar tudo o
que falta, repetir só com o que falhou, parar quando uma passagem inteira
não desbloqueia nada de novo.

```csharp
var files = Directory.GetFiles(nativeDir, "*.so*").ToList();
bool progress = true;
while (progress && files.Count > 0)
{
    progress = false;
    var stillFailing = new List<string>();
    foreach (var f in files)
    {
        try { NativeLibrary.Load(f); progress = true; }
        catch { stillFailing.Add(f); }
    }
    files = stillFailing;
}
```

Isto funciona **independentemente** do que já estiver instalado no
contentor de destino — é autossuficiente, não depende de nenhuma
suposição sobre o ambiente do ODC.

## 9. Resumo do checklist para o próximo componente com dependências nativas

1. `dotnet publish -r linux-x64 --self-contained false` e verificar o que
   aparece automaticamente (bom sinal se `.so` aparecerem sozinhos).
2. Para qualquer pacote sem `.so`/`.dylib` automáticos: instalar num
   contentor **`amazonlinux:2023`** (ver secção 10 — NÃO Debian), copiar
   os ficheiros reais.
3. `ldd` em cada `.so` copiado, recursivamente, até não sobrar nenhum
   `=> not found`.
4. Testar tudo dentro de `docker run --platform linux/amd64
   amazonlinux:2023` com o .NET runtime instalado — nunca assumir que
   "deve funcionar" sem testar, e nunca testar num Debian a pensar que é
   equivalente (ver secção 10).
5. Se houver falhas de carregamento de bibliotecas nativas, implementar o
   pré-carregamento por ponto fixo (secção 8) em vez de mexer em
   variáveis de ambiente.
6. Verificar o tamanho do `.zip` final (comprimido) fica ≤ 50MB antes do
   upload — binários comprimem bem, não entrar em pânico com o tamanho
   descomprimido.
7. Antes de gastar tempo a compilar/embalar binários nativos, confirmar o
   SO real com a técnica da secção 10 (ação de diagnóstico) — é rápido e
   evita todo o trabalho de secções 2-6 assente numa suposição errada.

## 10. CRÍTICO: o runtime real do ODC é AWS Lambda + Amazon Linux 2023, não Debian

**Descoberta confirmada em produção (18 Ago 2026)**, via uma ação de
diagnóstico dedicada (`DiagnoseEnvironment`, só chama
`RuntimeInformation.OSDescription` etc. e lê `/etc/os-release`), chamada
diretamente via `test_setup_start` + `exec_in_app` (sem depender do
browser do utilizador):

```
OSDescription: Amazon Linux 2023.12.20260727
BaseDirectory: /var/task/          ← path clássico do AWS Lambda
FrameworkDescription: .NET 8.0.28
IsLinux: True
```

`/var/task/` é a pasta onde o AWS Lambda extrai o código de uma função —
isto confirma que **cada External Library ODC corre como uma função AWS
Lambda**, sobre **Amazon Linux 2023** (uma distro baseada em RPM/Fedora),
não sobre uma imagem Debian/Ubuntu genérica.

**Porque é que isto importa tanto**: todo o trabalho de bibliotecas
nativas Linux feito antes desta descoberta (para o PdfImageHelper, OCR
via Tesseract) assumiu `mcr.microsoft.com/dotnet/runtime:8.0` +
`debian:bookworm-slim` como proxy do ambiente real do ODC. Isso pareceu
razoável (o `dotnet/runtime` image É Debian-based) e todo o teste local em
Docker passou — mas o runtime real é **Amazon Linux 2023**, uma distro
completamente diferente (glibc, versões de bibliotecas, e o próprio
gestor de pacotes — `dnf`/RPM em vez de `apt`/`.deb`). Binários `.so`
extraídos de um Debian não têm garantia nenhuma de serem ABI-compatíveis
com Amazon Linux 2023. Isto é a explicação mais provável para os crashes
de produção não-apanháveis (`AccessViolationException`-like, ~2s dentro
da execução de OCR) apesar de todos os testes locais em Docker Debian
terem passado sem problema nenhum.

**Regra para o próximo componente com dependências nativas**: nunca
assumir Debian como proxy do runtime ODC. Extrair sempre os `.so` de um
contentor `amazonlinux:2023`:

```bash
docker run --rm --platform linux/amd64 -v <pasta-saida>:/out amazonlinux:2023 sh -c "
  dnf install -y <pacote>
  rpm -ql <pacote> | grep '\.so' | xargs -I{} cp -L {} /out/
"
```

Nota: o Amazon Linux 2023 não tem os repositórios EPEL ativados por
omissão e o seu conjunto de pacotes é muito mais pequeno que o do Debian
— pacotes como `tesseract`/`leptonica` podem não estar disponíveis via
`dnf` diretamente, ao contrário do `apt-get install` no Debian. Nesse
caso, compilar a partir do código-fonte dentro do próprio contentor
`amazonlinux:2023` (usando o `gcc`/`glibc` nativos dessa imagem) é a
forma mais garantida de produzir binários ABI-compatíveis com o runtime
real do ODC — mais lento, mas sem a incerteza de misturar RPMs de outra
distro.

**Regra geral, para qualquer dúvida futura sobre o ambiente real do
ODC**: construir uma ação de diagnóstico read-only pequena (como
`DiagnoseEnvironment` acima) e chamá-la via `test_setup_start` +
`exec_in_app` **antes** de investir tempo a replicar o ambiente
localmente por adivinhação. Custa poucos minutos e elimina a incerteza
por completo — é assim que esta descoberta foi feita.

### Resultado real da recompilação (18 Ago 2026)

Compilar Leptonica 1.82.0 + Tesseract 5.3.4 a partir do código-fonte
dentro de `amazonlinux:2023` (dependências de imagem — libjpeg-turbo,
libpng, libtiff, giflib, libwebp, openjpeg2 — instaladas via `dnf`,
disponíveis nos repositórios base sem EPEL) produziu um `ldd` limpo, sem
nenhum `=> not found`, ao contrário da tentativa anterior com binários
Debian.

Dois cuidados extra que fizeram diferença real no tamanho final:

1. **`strip --strip-unneeded`** em todos os `.so` (dentro de um contentor
   Linux — o `strip` do macOS não lê ELF) — reduziu `libtesseract.so` de
   60.9MB para 3.4MB e `liblept.so` de 8.9MB para 2.7MB. Sem isto, o zip
   final não caberia confortavelmente em lado nenhum.
2. **Não bundlar `libc.so.6`/`libm.so.6`**: como o build corre dentro do
   mesmo `amazonlinux:2023` que é o runtime real do ODC (confirmado pela
   secção anterior), a glibc do próprio host já está lá — carregar uma
   glibc própria dentro do processo de um Lambda .NET já em execução é
   arriscado (o CLR já está ligado à glibc do sistema) e desnecessário.
3. `cp -L` em ficheiros que são normalmente symlinks (ex:
   `libtesseract.so` → `libtesseract.so.5` → `libtesseract.so.5.0.3`)
   copia o conteúdo completo três vezes em vez de manter os symlinks —
   reparar isto sozinho poupou ~120MB. Ao copiar de um `make install`
   normal, confirmar sempre com `ls -la` se o que parece um ficheiro
   pequeno não é na verdade três cópias do mesmo binário grande.

Resultado final: **15MB descomprimido** (bibliotecas nativas) → zip
completo da library (DLLs + nativos, sem `tessdata/`) em **21MB** — bem
abaixo do limite real do Portal (90MB) e menor que a tentativa Debian
anterior (68MB descomprimido / 45.3MB no zip), apesar de agora ser
ABI-compatível com o ambiente real.

## 11. Ficheiros de conteúdo (ex: dados de treino de OCR): meter dentro do
próprio zip da library, não depender de "ODC App Resources"

Documentei inicialmente (copiando o que a documentação do TEXTractor
sugere para si próprio) que ficheiros de conteúdo como o `tessdata` do
Tesseract deviam ser adicionados como **ODC App Resources** na app
consumidora, com "Deploy Action: Deploy to Target Directory" e renomeados
com `.bin` para passar a whitelist de extensões. **Nunca cheguei a
confirmar se isso funciona mesmo para uma External Library** — App
Resources são um mecanismo da *app*, e uma External Library corre como
uma função Lambda própria e isolada (confirmado pela secção 10), pelo que
não é óbvio que os ficheiros da app fiquem visíveis no sistema de
ficheiros da library.

Isto ficou por testar durante semanas — só descobri o problema real (OCR
a falhar silenciosamente com "Exception has been thrown by the target of
an invocation", sintoma de `tessdata` em falta) já depois de resolver o
crash dos binários nativos, e só então percebi que nunca tinha
completado este passo.

**Lição**: para qualquer ficheiro de conteúdo que a library precise em
runtime (dados de treino, certificados, templates, etc.), a forma
simples e já comprovada é meter o ficheiro dentro da própria pasta de
publish da library (via `<None Include="..." CopyToOutputDirectory=... />`
no `.csproj`, tal como os `.so` nativos) e apontar o código para
`AppContext.BaseDirectory/<pasta>` — o mesmo mecanismo que já sabemos que
funciona, em vez de introduzir uma dependência não verificada num
mecanismo pensado para a app, não para a library. Só vale a pena
investigar App Resources se o ficheiro for grande demais para caber no
zip da library dentro do limite do Portal (90MB).

**Regra geral**: nunca copiar uma instrução de deployment de outro
componente (mesmo que documentada oficialmente, como no caso do
TEXTractor) sem a testar contra o cenário real — "funciona para X" não
implica "funciona para Y", especialmente quando X e Y correm em unidades
de deployment diferentes.

## 12. `libdl` desapareceu no glibc 2.34+ (Amazon Linux 2023 tem-no,
Debian bookworm não repara) — e como testar isto localmente a sério

Descoberto via o erro real (finalmente visível depois da correção da
secção seguinte sobre `TargetInvocationException`):

```
DllNotFoundException: Unable to load shared library 'libdl' ...
/var/task/GeneratedExternalLibrary/libdl.so: cannot open shared object file
```

**Causa**: a partir do glibc 2.34, as funções do `libdl` (`dlopen`,
`dlsym`, `dlclose`, ...) foram fundidas diretamente dentro da própria
`libc.so.6`. Alguns SOs mantêm um `libdl.so.2` vazio só para
compatibilidade binária com executáveis antigos (o Debian bookworm, por
exemplo, ainda o tem, apesar do seu glibc ser 2.36) — **o Amazon Linux
2023 não o tem de todo**. O loader interno do pacote `Tesseract`
(InteropDotNet) faz `[DllImport("libdl")]`, e isso nunca vai encontrar
nada para carregar num sistema que genuinamente não tem esse ficheiro —
não é um problema de *search path*, é a ausência real do ficheiro.

**Correção certa**: não tentar fabricar um `libdl.so` falso (copiar a
`libc` e mudar o nome não funciona — o `SONAME` embutido no ELF continua
a ser `libc.so.6`, não engana ninguém). Em vez disso, interceptar a
resolução via `NativeLibrary.SetDllImportResolver` e redirecionar
pedidos por `"libdl"`/`"dl"` diretamente para `NativeLibrary.Load("libc.so.6")`:

```csharp
NativeLibrary.SetDllImportResolver(
    typeof(Tesseract.TesseractEngine).Assembly,
    (libraryName, assembly, searchPath) =>
    {
        if (libraryName.Equals("libdl", StringComparison.OrdinalIgnoreCase) ||
            libraryName.Equals("dl", StringComparison.OrdinalIgnoreCase))
        {
            return NativeLibrary.Load("libc.so.6");
        }
        return IntPtr.Zero; // deixa cair para a resolução normal
    });
```

**Nota lateral importante**: o `TargetInvocationException` genérico que
o `HighCodeInvoker` do ODC devolve (via reflection) esconde a causa real
por trás de `ex.Message` = "Exception has been thrown by the target of
an invocation." — sem desembrulhar `ex.InnerException` até ao fundo,
este erro é impossível de diagnosticar a partir do que chega ao
utilizador final. Vale sempre a pena ter uma função `DescribeException`
que percorre a cadeia de `InnerException` antes de devolver uma
`ErrorMessage` ao chamador.

### Como testar isto localmente A SÉRIO (não em Debian)

O erro `libdl` **não se reproduz** no `mcr.microsoft.com/dotnet/runtime:8.0`
(é Debian, que ainda tem o `libdl.so.2` de compatibilidade) — testar só
aí dá uma falsa sensação de segurança. Para replicar fielmente o
ambiente real do ODC, instalar o próprio .NET runtime dentro de um
`amazonlinux:2023` genuíno:

```bash
docker run --rm --platform linux/amd64 amazonlinux:2023 sh -c "
  dnf install -y dotnet-runtime-8.0
  dotnet --list-runtimes
"
```

Isto confirmou até a versão exata (.NET 8.0.28) reportada pelo
`DiagnoseEnvironment` contra o ambiente real — a forma mais fiável de
testar sem gastar mais um ciclo de upload/publish no ODC é publicar o
projeto (`dotnet publish -r linux-x64`) e a app de teste para essa mesma
RID, montar as duas pastas via `-v` num `docker run` com este mesmo
contentor, e correr diretamente. Confirmado a funcionar de ponta a ponta
(OCR real, texto extraído corretamente) antes mesmo de fazer novo upload
para o ODC — poupa imenso tempo de round-trip.

## 13. Ficheiros grandes via URL: `NewRequest` guarda bem, mas "ecrã" não é
endpoint — precisa de uma REST API a sério

Para suportar ficheiros acima do limite de payload inline (5.5MB) das
External Libraries, o padrão é: guardar o ficheiro algures, obter um URL,
chamar a variante `*FromUrl` da action. Duas armadilhas reais encontradas
a montar isto:

**Armadilha 1 — o mecanismo do TEXTractor (`NewRequest`) não serve para
nós.** `NewRequest` guarda bem os bytes numa Entity local (isso funciona,
é só ODC nativo) mas constrói URLs que apontam para um serviço externo do
próprio TEXTractor (`/TEXTractorDemo/rest/APIs/GetFile`) que não existe
no nosso tenant — dá sempre 404. **Reutilizar a parte de armazenamento
(`NewRequest`/`RequestFileContent`) é seguro; confiar no URL que ele
devolve não é.**

**Armadilha 2 — um "ecrã" com um nó de Download não é um endpoint HTTP
normal.** Em apps Reactive (SPA), um ecrã é uma rota do lado do
**cliente** — só funciona dentro de um browser a correr o JavaScript da
app. Um pedido HTTP direto ao mesmo URL (feito por outro processo do
servidor, como uma chamada `HttpClient.GetByteArrayAsync` dentro da nossa
própria library) recebe sempre a casca HTML da SPA (`Content-Type:
text/html`, o `index.html` gerado), nunca os bytes reais — não interessa
o que o ecrã faz internamente nem que autenticação anónima esteja
ativada. **Confirmado só depois de testar com `curl -D -` diretamente
contra o URL** — a afirmação inicial de que "isto já funciona como
endpoint" (minha e do Mentor) estava errada; só a verificação direta
(inspecionar `Content-Type` e os bytes reais da resposta) revelou isto.

**A solução real**: expor uma **REST API** (Integrations → REST no
OutSystems, não um ecrã) com um método GET que devolve o binário
diretamente no corpo da resposta HTTP (`Content-Type:
application/octet-stream`), sem wrapping em JSON. Confirmado a funcionar
via `curl` (cabeçalho e bytes corretos, incluindo o `%PDF-...` no início)
antes de o ligar à library.

**Lição geral**: nunca confiar que um URL "deve funcionar" para um
consumidor server-to-server sem o testar diretamente (`curl -D -
-o ficheiro <url>` e inspecionar cabeçalhos + primeiros bytes) — nem
quando a descrição do mecanismo (nossa ou do Mentor) parece plausível.

## 14. OCR síncrono pode ultrapassar o limite de 10s do OutSystems para
imagens complexas — não é um bug, é uma característica

Confirmado com dados reais: um PDF de texto puro de 10MB processa em
menos de 1 segundo (sem OCR, só extração de texto real). Uma imagem
pequena (434×468px) mas com conteúdo denso (captura de ecrã com muito
texto pequeno e ícones) fez o Tesseract demorar mais que os 10 segundos
que o OutSystems permite para uma chamada síncrona de ecrã — confirmado
pelos `app_logs` (`ActionReadTextFromImage2` cancelado por
`CancellationToken`, não um erro de routing nem de mecanismo).

O tempo de OCR depende da **complexidade do conteúdo** (quantidade de
texto, contraste, ruído), não só do tamanho em pixels ou em bytes do
ficheiro — uma imagem pequena mas densa pode ser mais lenta que uma
imagem grande mas simples. O pré-processamento de upscale (que melhora a
qualidade do OCR, ver README) agrava isto para imagens pequenas com muito
detalhe, já que aumenta bastante a área que o Tesseract tem de varrer.

**Não há correção rápida para isto dentro do modelo síncrono atual** — é
uma limitação arquitetural do OutSystems (chamadas de ecrã síncronas têm
um teto de tempo fixo), não do nosso código. A solução própria seria
processamento assíncrono: dispar o OCR como processo em background
(Timer, ou uma fila), devolver logo um identificador ao ecrã, e o ecrã
fazer polling até o resultado estar pronto — o mesmo padrão que o
`NewRequest`/`RequestId` já usa para outra coisa, aplicado aqui à duração
do processamento em vez de ao tamanho do payload. Fica como trabalho
futuro, não resolvido nesta sessão.

## 15. `AccessViolationException` em `PdfPig.NameToken.Create` sob QEMU
local — confirmado como falso positivo, não reproduz em hardware real

Ao testar o deskew (ver README, secção "OCR quality"), 4 ficheiros PDF
diferentes ("3 month bank statement" ×3 idênticos, 2 ficheiros
"account_statement...", "payslips_encrypted.pdf") rebentaram o processo
inteiro com `System.AccessViolationException` dentro de
`UglyToad.PdfPig.Tokens.NameToken.Create` — sempre o mesmo ponto do
código (o cache de interning de nomes do PdfPig), mas com sinal Unix
diferente a cada corrida no mesmo ficheiro (`Aborted` vs `Segmentation
fault`), o que é a assinatura clássica de um bug de tradução de código
sob emulação QEMU (x86_64 emulado em Mac ARM), não um bug determinístico
no código gerido. Um dos crashes ocorreu mesmo dentro de
`String.GetNonRandomizedHashCode()`, reforçando a suspeita: hashing de
strings usa instruções vetorizadas (SSE4.2/AVX) que o QEMU por vezes
traduz incorretamente.

**Confirmado como falso positivo**: o ficheiro "3 month bank statement"
que rebentava sempre localmente foi testado diretamente contra o
ambiente real (`indigo-dev.outsystems.app`, via Playwright) e extraiu o
texto perfeitamente, sem qualquer erro — a primeira tentativa falhou por
um motivo completamente à parte (timeout de ligação SSL ao Postgres,
visível nos `app_logs`, nada a ver com o PdfPig), e a segunda tentativa
teve sucesso total.

**Lição**: um crash só visível sob QEMU local não é, por si, motivo para
alterar o código de produção — mas também não deve ser ignorado sem
verificação. O teste decisivo é sempre contra o ambiente real, nunca
contra a emulação local isolada. Já é a segunda vez nesta sessão que este
padrão exato acontece (ver secção 10 sobre o runtime AL2023 vs Debian).

## 16. OCR de manuscritos via ONNX Runtime (RapidOcrNet/PP-OCRv6) — sem
compilação nativa, mas com um limite de tamanho a respeitar

Contexto completo da decisão em
`docs/superpowers/plans/2026-09-11-rapidocr-handwriting.md`: o Tesseract
lê bem texto impresso mas destrói texto manuscrito; testado lado a lado
contra um documento real (certidão médica com nome/datas/condição escritos
à mão), o PaddleOCR (mesma família de modelos do RapidOcrNet) leu a maioria
dos campos manuscritos corretamente, enquanto um modelo transformer
dedicado a manuscrito (TrOCR) teve resultados piores que o próprio
Tesseract neste tipo de documento — está otimizado para linhas isoladas
limpas, não para campos preenchidos por cima de pontilhado impresso.

**A grande vantagem sobre o Tesseract**: `Microsoft.ML.OnnxRuntime` (a
dependência do pacote `RapidOcrNet`) publica os seus próprios binários
nativos oficiais `linux-x64` — nada da dor da secção 6-10 deste documento
(compilar `libtesseract`/`liblept` de raiz para AL2023, redirecionar
`libdl`, pré-carregar `.so` manualmente). É só mais um pacote NuGet normal.

**A armadilha em que quase caí — tamanho do modelo vs. limite de upload**:
o preset "medium" do PP-OCRv6 (o que dá melhor qualidade, usado nos testes
iniciais) pesa **~138MB** (62MB detector + 76MB reconhecedor) só em
modelos ONNX. Isso não cabe de forma nenhuma no limite real do Portal ODC
documentado na secção 2 deste ficheiro (**90MB** por zip, e a ferramenta
MCP só aceita 50MB). A solução foi trocar para o preset "small" (~10MB
detector + ~21MB reconhecedor = ~31MB) — que por coincidência é também a
configuração por omissão da própria biblioteca Python `rapidocr`, logo não
é uma escolha exótica — testado lado a lado e sem perda de qualidade
percetível no documento de teste. **Lição**: ao escolher um modelo/asset
externo para embutir numa External Library, verificar sempre o tamanho
final combinado contra o limite real do Portal *antes* de investir tempo a
integrar a versão "melhor" — o preset mais pesado pode simplesmente não
ser deployável.

**Atualização — testado contra Linux real via Docker (secção 5), não só
macOS**: correu-se o `publish -r linux-x64` real e executou-se dentro de
`mcr.microsoft.com/dotnet/runtime:10.0` (`--platform linux/amd64`, emulado
via QEMU num Mac Apple Silicon). Resultado:

- `libonnxruntime.so`, `libSkiaSharp.so` e o `RapidOcrNet` carregam e
  correm corretamente em Linux real — zero problemas de biblioteca nativa,
  ao contrário da saga completa do Tesseract nas secções 6-12. A extração
  de texto do documento manuscrito deu exatamente a mesma qualidade que no
  Mac.
- **Armadilha apanhada nesta verificação**: um projeto de teste
  descartável (`ProjectReference` para `DocLens.csproj`) não recebeu o
  classificador `models/v5/*.onnx` automaticamente — o mesmo problema de
  "conteúdo não flui através de `ProjectReference`" da secção 11, mas do
  lado do pacote NuGet em vez de um `<None>` local. **Isto só afeta
  projetos de teste que consomem o DocLens via `ProjectReference`** — o
  `dotnet publish` direto do próprio `DocLens.csproj` (o artefacto real
  que se zipa para o ODC) já inclui o ficheiro certo, confirmado a olhar
  diretamente para a pasta de publish.
- **Preocupação séria, ainda por resolver**: uma chamada de OCR ao
  documento manuscrito demorou **112 segundos** dentro do container QEMU
  emulado. É expectável que isto esteja fortemente inflacionado — a
  emulação de instruções vetoriais/SIMD (o que o ONNX Runtime usa
  intensamente) é uma fraqueza conhecida e desproporcional do QEMU em modo
  utilizador, ao contrário de código genérico — mas **não há forma de
  confirmar o tempo real em hardware x64 nativo sem testar num tenant ODC
  real**. Dado que a secção 14 já documenta que OCR síncrono pode
  ultrapassar o limite de 10s do OutSystems mesmo só com Tesseract, isto
  **tem de ser medido no ambiente real antes de expor esta OCR a uma
  chamada de ecrã síncrona** — se for lento também lá, a mitigação já
  documentada (processamento assíncrono via `NewRequest`/polling, secção
  14) aplica-se igualmente aqui.
- **Dois crashes na mesma verificação, não relacionados com OCR**: um
  `NullReferenceException` a ler um PDF de texto simples, e um
  segmentation fault (`qemu: uncaught target signal 11`) a ler um PDF
  encriptado — ambos em código puro do `PdfPig`, nada a ver com
  `RapidOcrEngine`. O segfault aconteceu exatamente no mesmo ficheiro
  (`payslips_encrypted.pdf`) já investigado e confirmado como falso
  positivo específico do QEMU na secção 15. Pela mesma lição dessa secção,
  **não alterar código de produção com base nestes dois crashes** — mas
  também não os apagar da memória: se aparecerem outra vez num teste
  contra o tenant real, deixam de ser "só QEMU".

**Resumo do estado real (não otimista)**: a integração funciona e lê
manuscrito corretamente em Linux genuíno, não só no Mac. O que falta
antes de confiar nisto em produção é exclusivamente testar no tenant ODC
real: (1) confirmar que a latência não estoura o limite síncrono do
OutSystems, e (2) confirmar que os dois crashes de PdfPig não reproduzem
fora do QEMU (historicamente não reproduziram).

**Tamanho final do zip de deployment, medido a sério** (publish real +
zip, não estimativa): **58MB** — depois de também remover ~12MB de DLLs
Windows do pacote `Tesseract` (`x86/`, e os `.dll` dentro de `x64/`) que
nunca são usados no runtime Linux e vinham sendo incluídos sem necessidade
mesmo antes desta integração. Cabe confortavelmente no limite real do
Portal (90MB), mas **excede o cap rígido de 50MB da ferramenta MCP
`extlib_upload`** — o upload desta versão da library tem de ser feito
manualmente pelo Portal ODC, não pela ferramenta MCP.
