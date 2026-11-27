# Decisões — Extração de dados contratuais

- Poppler lê a camada textual sem perda por OCR nas páginas aproveitáveis. Tesseract local cobre as páginas em imagem. Em amostras fornecidas, seis PDFs não apresentaram texto direto e outro apresentou apenas texto repetitivo. OCR integral ou IA generativa acrescentariam custo sem resolver a verificação da origem dos campos.
- Uma tabela por versão de documento mantém estado, vínculos e resultado estruturado em PostgreSQL. O resultado variável por operação bancária fica no JSON, sem usar Excel durante a operação.
- O worker fica no Docker existente. Um serviço hospedado dedicado limita o trabalho a um contrato por instância e evita atrasar as outras filas. A concorrência é validada no banco.
