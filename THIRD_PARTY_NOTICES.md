# Avisos de terceiros

Bibliotecas de runtime incluídas no `wwwroot`:

| Biblioteca | Versão | Licença | Uso |
| --- | --- | --- | --- |
| [docx-preview](https://github.com/VolodymyrBaydalka/docxjs) | 0.4.1 | Apache-2.0 | Renderizar `.docx` no visualizador de anexos (cliente) |
| [JSZip](https://github.com/Stuk/jszip) | 3.10.1 | MIT / GPL-3.0 (dupla) | Dependência do docx-preview para abrir o pacote `.docx` |
| [SheetJS Community Edition](https://sheetjs.com/) | 0.18.5 | Apache-2.0 | Ler e mostrar planilhas `.xlsx`, `.xls` e `.ods` no cliente |

Arquivos:

- `wwwroot/js/vendor/docx-preview.min.js`
- `wwwroot/js/vendor/jszip.min.js`
- `wwwroot/js/vendor/xlsx.full.min.js`

Os textos completos das licenças estão em `wwwroot/js/vendor/licenses/`.

Esses scripts são carregados sob demanda (somente quando o usuário abre um
anexo desses tipos); nenhum documento é enviado para conversão no servidor.
