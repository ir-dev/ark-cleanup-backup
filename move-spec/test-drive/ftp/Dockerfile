# Debian's vsftpd: Alpine's 3.0.5 build segfaulted (exit 139) after the first TLS session.
FROM debian:bookworm-slim
RUN apt-get update && apt-get install -y --no-install-recommends vsftpd openssl && rm -rf /var/lib/apt/lists/* \
 && mkdir -p /var/run/vsftpd/empty /etc/vsftpd
COPY entry.sh /entry.sh
RUN chmod +x /entry.sh
EXPOSE 21 30000-30009
ENTRYPOINT ["/entry.sh"]
