FROM golang:1.26.4-bookworm AS build
ENV GOMAXPROCS=2 GOFLAGS=-p=2 CGO_ENABLED=0
RUN --mount=type=cache,target=/go/pkg/mod --mount=type=cache,target=/root/.cache/go-build \
    go install github.com/minio/minio@7aac2a2c5b7c882e68c1ce017d8256be2feea27f && \
    go install github.com/minio/mc@77f82e18b5401a65958f1619df6ebb994634bd88

FROM debian:bookworm-slim
COPY --from=build /go/bin/minio /go/bin/mc /usr/local/bin/
ENTRYPOINT ["minio"]
