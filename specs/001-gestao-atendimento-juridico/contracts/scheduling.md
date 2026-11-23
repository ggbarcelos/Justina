# Contrato de coordenação da agenda — entrega inicial

Este contrato descreve a API genérica de reuniões com reserva em calendário. Ele é independente do fluxo de sugestões de horário do parceiro (`meeting-request`), em que o comercial fornece um link HTTPS já criado no Teams e o Justina envia convites por e-mail sem criar reuniões, conectar, consultar ou escrever em agendas.

Base `/api/v1`; sessão online da equipe interna ou parceiro comercial, ação concedida e vínculo autorizado ao atendimento. Parceiro é obrigatório desde o cadastro; ator vem da sessão. Cliente final combina o horário fora da Justina. Consultar disponibilidade não reserva horário.

## HTTP e estados observáveis

| Método e rota | Contrato | Resultado e erros |
| --- | --- | --- |
| `GET /attendances/{id}/schedule-options` | Janela UTC, timezone de exibição e duração válida | 200 opções da agenda e ocupações locais; 401/403/404; 503 se Graph não permitir consulta confiável |
| `POST /attendances/{id}/meeting` | start/end, timezone, participantes, expectedVersion e Idempotency-Key | 202 operação persistida; Location para consulta; 409 sobreposição local, versão ou chave com outro payload; replay retorna a mesma operação: 202 pendente ou 200 terminal com estado/resultado |
| `PUT /attendances/{id}/meeting` | Novo intervalo/participantes, revisão e Idempotency-Key | 202 operação; horário confirmado anterior permanece separado; replay terminal retorna 200 com estado/resultado |
| `GET /attendances/{id}/meeting/operations/{operationId}` | Atendimento e operação opacos | 200 operationId, state, reasonCode permitido, requestedInterval, confirmedMeeting e alternativas quando disponíveis; 404 para operação fora do vínculo; reautorizar a cada leitura |

Todos os comandos exigem CSRF. Antes da aceitação durável, falha de infraestrutura pode retornar 503 sem operação criada. Depois de aceitar intenção, falha externa é estado consultável da mesma operação; não transformar pendência em 503 que sugira nova tentativa independente. `202` não significa reunião confirmada nem convite recebido. A confirmação só ocorre após verificar evento, horário e link Teams e persistir o resultado.

Estados: pending → processing → succeeded, conflict ou failed. Resposta externa incerta vira reconciling; preservar operação, reserva e diagnóstico permitido. Conflito descoberto pelo worker aparece como estado conflict e novas opções, sem tentar mudar retrospectivamente o HTTP 202 original. Replay de estado terminal retorna sua representação com 200 inclusive em conflict/failed; somente succeeded indica confirmação. A UI distingue horário solicitado do confirmado e informa andamento/erro em texto acessível.

## Admissão atômica local

1. Autenticar, reautorizar ação/recurso e validar a forma dos dados. Localizar primeiro a chave no escopo atendimento/tipo de ação: mesma chave e hash retornam a operação existente antes de verificar revisão esperada ou mutação ativa; payload diferente gera 409. A autoria original da operação é preservada.
2. Para tentativa nova, obter a linha canônica OrganizerSchedule por tenant + mailbox estável do organizador; sua criação é idempotente e tem restrição única. Em transação curta READ COMMITTED, bloquear essa linha com SELECT FOR UPDATE e repetir a busca idempotente antes de validar revisão, mutação ativa e reservas. A unicidade da chave no banco cobre a corrida; se outra transação venceu, reautorizar e recarregar sua operação/hash, sem criar intenção duplicada.
3. Somente para tentativa ainda nova, validar revisão e uma mutação ativa por reunião; ler reservas e recusar sobreposição entre intervalos semiabertos UTC `[start,end)` quando existing.start < requested.end e requested.start < existing.end; exigir start < end. Intervalos adjacentes são permitidos. No reagendamento, excluir somente reservas da própria reunião.
4. Persistir MeetingReservation, SchedulingOperation e intenção de execução na mesma transação e liberar o lock no commit. Não fazer chamada Graph com transação aberta. O organizador é a chave comum mesmo quando os atendimentos pertencem a parceiros diferentes.

Qualquer criação, alteração ou liberação de reserva, inclusive por recuperação do worker, usa a mesma coordenação. A identidade local da reunião é alocada na transação da primeira operação, antes de Graph; a restrição única de operação ativa também cobre essa primeira criação. Essa unicidade e os tokens de concorrência ficam no banco. SQL de lock fica isolado na persistência de Scheduling, exercitado contra PostgreSQL real; nenhum DbContext/SQL no endpoint ou na PWA.

## Graph, worker e incerteza

Worker reivindica operação por lease e geração persistidos, revalida ação/ator/recurso e consulta o calendário imediatamente antes da mutação. Criação usa event com isOnlineMeeting=true, onlineMeetingProvider=teamsForBusiness, participantes, transactionId estável da operação e marcador de propriedade estendida próprio. Guardar event.id estável quando suportado, changeKey, intervalo e onlineMeeting.joinUrl. TransactionId deduplica retries da mesma criação; não é reserva para operações diferentes e não autoriza presumir janela ilimitada de deduplicação.

Em timeout ou crash após envio, manter reserva e estado reconciling. Buscar evento pelo marcador da operação antes de repetir criação, respeitando paginação; se localizado, verificar e reconciliar. Se ausência/resultado continuar incerto, não criar outra identidade nem liberar horário por vencimento de lease/TTL. Após limite de tentativas, manter pendência com intervenção operacional identificável. Fencing evita finalização local por worker obsoleto, mas não cancela uma chamada Graph já transmitida.

Reagendamento conserva reserva current antiga e proposed pretendida enquanto pendente/incerto. Antes do PATCH, ler o evento atual e consultar calendarView paginado no intervalo pretendido para obter IDs, ocorrências e exceções. Excluir somente o ID exato do próprio evento; não descontar free/busy agregado nem ignorar todos os eventos com mesmo assunto/horário. Outro evento bloqueante continua conflito. Preservar conteúdo Teams ao atualizar corpo/participantes.

Após PATCH e releitura coerentes, confirmar novo intervalo e liberar reserva antiga em transação curta coordenada. Falha definitiva comprovadamente sem mudança mantém o evento/reserva anterior e libera somente proposed; resposta incerta mantém ambas. Não basear a correção do algoritmo em garantia If-Match do PATCH Graph não validada no contrato.

Este recorte não acrescenta cancelamento de reunião ao produto. Caso uma futura mudança introduza cancelamento, sua reserva só poderá ser liberada após confirmação remota/reconciliação, pelo mesmo protocolo; não tratar aceitação 202 como cancelamento concluído.

## Limite de coordenação e validação

O lock protege admissões feitas pela Justina entre suas réplicas. Escritores externos do Outlook não participam da transação: revalidar antes e depois, reconciliar eventos e registrar conflito externo/ação operacional quando detectado. Não prometer atomicidade distribuída entre verificar disponibilidade e gravar evento. Sem leitura suficiente, manter pendência e nunca informar disponibilidade/confirmar ficticiamente.

Teste decisivo: duas instâncias e PostgreSQL real, dois atendimentos e duas chaves diferentes, mesma barreira e intervalos sobrepostos para o mesmo organizador — somente uma operação/reserva admitida, outra 409 e nenhum segundo POST Graph. Repetir a mesma chave/hash com expectedVersion original durante processamento e após conclusão deve retornar a mesma operação 202/200, sem 409 pela revisão já avançada. Replay após conflict/failed retorna 200 com o estado terminal, sem confirmar reunião ou criar nova tentativa. Cobrir corrida da mesma chave, organizadores distintos, adjacência, payload alterado, revogação antes da execução, crash, lease vencido, timeout após criação, reconciliação por marcador e worker obsoleto.

No reagendamento, cobrir sobreposição com o próprio evento e com terceiro evento no mesmo período, paginação/recorrência e resposta incerta mantendo dois intervalos. Simular alteração externa entre leitura e escrita para demonstrar limite/reconciliação. Gate Graph em tenant de teste confere evento, participantes, link e convites recebidos em todas as caixas em até 5 min após confirmação; suíte padrão usa adaptador determinístico.

Rastreio: US3, FR-012–FR-017, SC-002/SC-003. [API inicial](initial-api.md), [arquitetura](../architecture.md#coordenação-de-agenda), [pesquisa](../research.md#10-concorrência-entre-atendimentos-na-agenda).
